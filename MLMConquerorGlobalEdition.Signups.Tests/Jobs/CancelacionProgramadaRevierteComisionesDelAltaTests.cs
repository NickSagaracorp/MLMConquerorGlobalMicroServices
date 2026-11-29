using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.Jobs;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Jobs;

/// <summary>
/// La cancelacion programada que vence revierte las comisiones del alta con la misma logica unica, solo dentro de los 14
/// dias del cobro (Builder por rango incluido).
/// </summary>
public class CancelacionProgramadaRevierteComisionesDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 10, 20, 1, 0, 0);

    private static IDateTimeProvider Reloj()
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(Ahora);
        return m.Object;
    }

    private static void Sembrar(AppDbContext db, string miembro, int diasDesdeElAlta)
    {
        var alta = Ahora.AddDays(-diasDesdeElAlta);
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = miembro, FirstName = "T", LastName = "U", MemberType = MemberType.Ambassador,
            Status = MemberAccountStatus.Active, EnrollDate = alta, Country = "US", CreatedBy = "seed"
        });
        db.Orders.Add(new Orders
        {
            Id = "ord-" + miembro, MemberId = miembro, OrderDate = alta, Status = OrderStatus.Completed, CreatedBy = "seed"
        });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = miembro, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, LastOrderId = "ord-" + miembro,
            CancellationDate = Ahora.Date, CreatedBy = "seed"
        });
        db.CommissionEarnings.Add(new CommissionEarning
        {
            Id = "e-" + miembro, BeneficiaryMemberId = "AMB-UPLINE", SourceMemberId = miembro, SourceOrderId = "ord-" + miembro,
            CommissionTypeId = 50, Amount = 10m, Status = CommissionEarningStatus.Paid, EarnedDate = alta,
            PaymentDate = alta.AddDays(4), CreatedBy = "seed"
        });
    }

    [Fact]
    public async Task Revierte_solo_las_altas_cobradas_hace_14_dias_o_menos()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 50, Name = "Builder Elite Silver", CommissionCategoryId = 6, IsActive = true, IsSponsorBonus = true,
            LevelNo = 3, Amount = 10m, CreatedBy = "seed"
        });
        Sembrar(db, "AMB-RECIENTE", diasDesdeElAlta: 12);
        Sembrar(db, "AMB-ANTIGUO", diasDesdeElAlta: 40);
        await db.SaveChangesAsync();

        await new ProcessScheduledCancellationsJob(db, Reloj()).ExecuteAsync();
        // Una segunda corrida (ya canceladas) no revierte de nuevo.
        await new ProcessScheduledCancellationsJob(db, Reloj()).ExecuteAsync();

        var negativos = await db.CommissionEarnings.AsNoTracking().Where(e => e.Amount < 0).ToListAsync();
        negativos.Should().ContainSingle();
        negativos[0].SourceMemberId.Should().Be("AMB-RECIENTE");
        negativos[0].CommissionTypeId.Should().Be(50);
        negativos[0].CreatedBy.Should().Be("system");
        (await db.MembershipSubscriptions.AsNoTracking().CountAsync(s => s.SubscriptionStatus == MembershipStatus.Cancelled))
            .Should().Be(2);
    }
}
