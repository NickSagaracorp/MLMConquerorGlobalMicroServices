using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.Members;
using MLMConquerorGlobalEdition.AdminAPI.Features.Members.UpdateMemberStatus;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.Members;

/// <summary>
/// Decision de Nick: suspender o terminar desde el admin revierte las comisiones del alta solo dentro de los 14 dias del
/// cobro; despues no se revierte nada. Inactivar no revierte.
/// </summary>
public class SuspensionYTerminacionRevierteComisionesDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 10, 20, 9, 30, 0);
    private const string Miembro = "AMB-000001";

    private static async Task<AppDbContext> SembrarAsync(int diasDesdeElAlta)
    {
        var db = InMemoryDbHelper.Create();
        var alta = Ahora.AddDays(-diasDesdeElAlta);
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = Miembro, FirstName = "Bob", LastName = "Jones", Country = "US", Status = MemberAccountStatus.Active,
            MemberType = MemberType.Ambassador, EnrollDate = alta, SponsorMemberId = "AMB-SPONSOR", CreatedBy = "prueba"
        });
        db.Orders.Add(new Orders
        {
            Id = "ord-alta", MemberId = Miembro, OrderDate = alta, Status = OrderStatus.Completed, TotalAmount = 199m, CreatedBy = "prueba"
        });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            Id = "sub-activa", MemberId = Miembro, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, LastOrderId = "ord-alta", IsAutoRenew = true,
            CreatedBy = "prueba"
        });
        db.CommissionTypes.AddRange(
            new CommissionType { Id = 2, Name = "Member Bonus Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true, LevelNo = 3, Amount = 40m, ReverseId = 30, CreatedBy = "prueba" },
            new CommissionType { Id = 30, Name = "Reverso Member Elite", CommissionCategoryId = 5, IsActive = true, CreatedBy = "prueba" },
            new CommissionType { Id = 50, Name = "Builder Elite Silver", CommissionCategoryId = 6, IsActive = true, IsSponsorBonus = true, LevelNo = 3, Amount = 10m, CreatedBy = "prueba" });
        db.CommissionEarnings.AddRange(
            new CommissionEarning
            {
                Id = "e-member", BeneficiaryMemberId = "AMB-SPONSOR", SourceMemberId = Miembro, SourceOrderId = "ord-alta",
                CommissionTypeId = 2, Amount = 40m, Status = CommissionEarningStatus.Paid, EarnedDate = alta, PaymentDate = alta.AddDays(4),
                CreatedBy = "prueba"
            },
            new CommissionEarning
            {
                Id = "e-builder", BeneficiaryMemberId = "AMB-UPLINE", SourceMemberId = Miembro, SourceOrderId = "ord-alta",
                CommissionTypeId = 50, Amount = 10m, Status = CommissionEarningStatus.Pending, EarnedDate = alta, PaymentDate = alta.AddDays(4),
                CreatedBy = "prueba"
            });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static async Task CambiarAsync(AppDbContext db, MemberAccountStatus estado)
    {
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("admin-001");
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(d => d.Now).Returns(Ahora);
        var r = await new UpdateMemberStatusHandler(db, usuario.Object, reloj.Object, new NoOpCacheService())
            .Handle(new UpdateMemberStatusCommand(Miembro, new UpdateMemberStatusRequest { Status = estado, Reason = "fraude" }),
                CancellationToken.None);
        r.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData(MemberAccountStatus.Suspended)]
    [InlineData(MemberAccountStatus.Terminated)]
    public async Task Dentro_de_los_14_dias_revierte_las_comisiones_del_alta(MemberAccountStatus estado)
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 6);

        await CambiarAsync(db, estado);

        var ganancias = await db.CommissionEarnings.AsNoTracking().ToListAsync();
        ganancias.Single(e => e.Id == "e-builder").Status.Should().Be(CommissionEarningStatus.Cancelled);
        ganancias.Single(e => e.Id == "e-member").Status.Should().Be(CommissionEarningStatus.Paid);
        var negativo = ganancias.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(30);
        negativo.Amount.Should().Be(-40m);
        negativo.CreatedBy.Should().Be("admin-001");
        negativo.Notes.Should().Contain("fraude");
    }

    [Theory]
    [InlineData(MemberAccountStatus.Suspended)]
    [InlineData(MemberAccountStatus.Terminated)]
    public async Task Despues_de_14_dias_no_revierte_nada(MemberAccountStatus estado)
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 20);

        await CambiarAsync(db, estado);

        var ganancias = await db.CommissionEarnings.AsNoTracking().ToListAsync();
        ganancias.Should().HaveCount(2);
        ganancias.Single(e => e.Id == "e-builder").Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Inactivar_no_revierte()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 6);

        await CambiarAsync(db, MemberAccountStatus.Inactive);

        (await db.CommissionEarnings.AsNoTracking().CountAsync(e => e.Status == CommissionEarningStatus.Cancelled || e.Amount < 0))
            .Should().Be(0);
    }

    [Fact]
    public async Task Suspender_y_despues_terminar_no_revierte_dos_veces()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 6);

        await CambiarAsync(db, MemberAccountStatus.Suspended);
        await CambiarAsync(db, MemberAccountStatus.Terminated);

        (await db.CommissionEarnings.AsNoTracking().CountAsync(e => e.Amount < 0)).Should().Be(1);
    }
}
