using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using MLMConquerorGlobalEdition.Billing.DTOs;
using MLMConquerorGlobalEdition.Billing.Features.Refund;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Billing.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;

using OrdersEntity = MLMConquerorGlobalEdition.Domain.Entities.Orders.Orders;

namespace MLMConquerorGlobalEdition.Billing.Tests.Features;

/// <summary>
/// Decision de Nick: la devolucion TOTAL desde el admin del pedido del alta revierte sus comisiones solo dentro de los 14
/// dias del cobro; despues, o si es una devolucion parcial, no se revierte nada.
/// </summary>
public class DevolucionRevierteComisionesDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 10, 20, 9, 30, 0);
    private const string Miembro = "AMB-000001";

    private static async Task<AppDbContext> SembrarAsync(int diasDesdeElAlta)
    {
        var db = TestDbContextFactory.Create();
        var alta = Ahora.AddDays(-diasDesdeElAlta);
        db.Orders.Add(new OrdersEntity { Id = "ord-alta", MemberId = Miembro, OrderDate = alta, Status = OrderStatus.Completed, TotalAmount = 100m, CreatedBy = "prueba" });
        db.PaymentHistories.Add(new PaymentHistory
        {
            Id = "pago-alta", OrderId = "ord-alta", MemberId = Miembro, Amount = 100m, GatewayName = nameof(WalletType.Dwolla),
            GatewayTransactionId = "tx-alta", TransactionStatus = PaymentHistoryTransactionStatus.Captured, CreatedBy = "prueba"
        });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            Id = "sub-1", MemberId = Miembro, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, IsAutoRenew = true, LastOrderId = "ord-alta",
            CreatedBy = "prueba"
        });
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = Miembro, SubscriptionId = "sub-1", MembershipLevelId = 3, OldStatus = MembershipStatus.Pending,
            NewStatus = MembershipStatus.Active, ChangedAt = alta, CreatedBy = "prueba"
        });
        db.CommissionTypes.AddRange(
            new CommissionType { Id = 2, Name = "Member Bonus Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true, LevelNo = 3, Amount = 40m, CreatedBy = "prueba" },
            new CommissionType { Id = 4, Name = "Fast Start 1", CommissionCategoryId = 2, IsActive = true, IsPaidOnSignup = true, TriggerOrder = 1, Amount = 150m, CreatedBy = "prueba" });
        db.CommissionEarnings.AddRange(
            new CommissionEarning
            {
                Id = "e-member", BeneficiaryMemberId = "AMB-SPONSOR", SourceMemberId = Miembro, SourceOrderId = "ord-alta",
                CommissionTypeId = 2, Amount = 40m, Status = CommissionEarningStatus.Pending, EarnedDate = alta,
                PaymentDate = alta.AddDays(4), CreatedBy = "prueba"
            },
            new CommissionEarning
            {
                Id = "e-fsb", BeneficiaryMemberId = "AMB-SPONSOR", SourceMemberId = Miembro, SourceOrderId = "ord-alta",
                CommissionTypeId = 4, Amount = 75m, Status = CommissionEarningStatus.Paid, EarnedDate = alta,
                PaymentDate = alta.AddDays(4), CreatedBy = "prueba"
            },
            new CommissionEarning
            {
                Id = "e-fsb-retenida", BeneficiaryMemberId = "AMB-SPONSOR", SourceMemberId = Miembro, CommissionTypeId = 4,
                Amount = 75m, Status = CommissionEarningStatus.OnHold, EarnedDate = alta, PaymentDate = alta.AddMonths(1),
                RebillDeadline = alta.AddMonths(1).AddDays(14), Notes = "rebill-50pct", CreatedBy = "prueba"
            });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static async Task DevolverAsync(AppDbContext db, decimal? importe = null)
    {
        var pasarela = new Mock<IGatewayService>();
        pasarela.Setup(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));
        var resolutor = new Mock<IGatewayResolver>();
        resolutor.Setup(r => r.Resolve(It.IsAny<WalletType>())).Returns(pasarela.Object);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("admin-1");
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(Ahora);
        var r = await new RefundHandler(db, resolutor.Object, usuario.Object, reloj.Object)
            .Handle(new RefundCommand(new RefundRequest { PaymentHistoryId = "pago-alta", Amount = importe, Reason = "cliente" }),
                CancellationToken.None);
        r.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Devolucion_total_dentro_de_14_dias_revierte_member_y_fast_start()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 10);

        await DevolverAsync(db);

        var ganancias = await db.CommissionEarnings.AsNoTracking().ToListAsync();
        ganancias.Single(e => e.Id == "e-member").Status.Should().Be(CommissionEarningStatus.Cancelled);
        ganancias.Single(e => e.Id == "e-fsb-retenida").Status.Should().Be(CommissionEarningStatus.Cancelled);
        var negativo = ganancias.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(4);
        negativo.Amount.Should().Be(-75m);
        negativo.Notes.Should().Contain("cliente");
    }

    [Fact]
    public async Task Devolucion_total_despues_de_14_dias_no_revierte()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 15);

        await DevolverAsync(db);

        var ganancias = await db.CommissionEarnings.AsNoTracking().ToListAsync();
        ganancias.Should().HaveCount(3);
        ganancias.Single(e => e.Id == "e-member").Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Devolucion_parcial_no_revierte()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 2);

        await DevolverAsync(db, importe: 30m);

        (await db.CommissionEarnings.AsNoTracking().SingleAsync(e => e.Id == "e-member")).Status
            .Should().Be(CommissionEarningStatus.Pending);
    }
}
