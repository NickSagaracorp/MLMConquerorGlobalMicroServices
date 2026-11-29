using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedAPICenter.DTOs;
using MLMConquerorGlobalEdition.SharedAPICenter.Features.ProcessRefundWebhook;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

using OrdersEntity = MLMConquerorGlobalEdition.Domain.Entities.Orders.Orders;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Webhooks;

/// <summary>
/// Decision de Nick: la devolucion o el contracargo TOTAL del pedido del alta revierten sus comisiones solo dentro de los
/// 14 dias del cobro. Una renovacion o un aviso parcial no las tocan.
/// </summary>
public class DevolucionDeLaPasarelaRevierteComisionesDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 10, 20, 9, 30, 0);
    private const string Miembro = "AMB-000001";

    private static async Task<AppDbContext> SembrarAsync(int diasDesdeElAlta, bool conRenovacion = false)
    {
        var db = InMemoryDbHelper.Create();
        var alta = Ahora.AddDays(-diasDesdeElAlta);
        db.Orders.Add(new OrdersEntity { Id = "ord-alta", MemberId = Miembro, OrderDate = alta, Status = OrderStatus.Completed, TotalAmount = 199m, CreatedBy = "prueba" });
        db.PaymentHistories.Add(new PaymentHistory
        {
            Id = "pago-alta", OrderId = "ord-alta", MemberId = Miembro, Amount = 199m, GatewayName = "Spreedly",
            GatewayTransactionId = "tx-alta", TransactionStatus = PaymentHistoryTransactionStatus.Captured, CreatedBy = "prueba"
        });
        if (conRenovacion)
        {
            db.Orders.Add(new OrdersEntity { Id = "ord-renov", MemberId = Miembro, OrderDate = Ahora.AddDays(-1), Status = OrderStatus.Paid, TotalAmount = 99m, CreatedBy = "prueba" });
            db.PaymentHistories.Add(new PaymentHistory
            {
                Id = "pago-renov", OrderId = "ord-renov", MemberId = Miembro, Amount = 99m, GatewayName = "Spreedly",
                GatewayTransactionId = "tx-renov", TransactionStatus = PaymentHistoryTransactionStatus.Captured, CreatedBy = "prueba"
            });
        }
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            Id = "sub-1", MemberId = Miembro, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, IsAutoRenew = true,
            LastOrderId = conRenovacion ? "ord-renov" : "ord-alta", CreatedBy = "prueba"
        });
        // El cobro del alta: la activacion de la suscripcion.
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = Miembro, SubscriptionId = "sub-1", MembershipLevelId = 3, OldStatus = MembershipStatus.Pending,
            NewStatus = MembershipStatus.Active, ChangedAt = alta, CreatedBy = "prueba"
        });
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 2, Name = "Member Bonus Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true, LevelNo = 3,
            Amount = 40m, CreatedBy = "prueba"
        });
        db.CommissionEarnings.Add(new CommissionEarning
        {
            Id = "e-member", BeneficiaryMemberId = "AMB-SPONSOR", SourceMemberId = Miembro, SourceOrderId = "ord-alta",
            CommissionTypeId = 2, Amount = 40m, Status = CommissionEarningStatus.Pending, EarnedDate = alta,
            PaymentDate = alta.AddDays(4), CreatedBy = "prueba"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static async Task AvisarAsync(AppDbContext db, string transaccion, decimal importe, string evento)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.SetupGet(r => r.Now).Returns(Ahora);
        var r = await new ProcessRefundWebhookHandler(db, reloj.Object).Handle(new ProcessRefundWebhookCommand("stripe",
            new WebhookPaymentPayload { Event = evento, TransactionId = transaccion, Amount = importe }));
        r.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
    }

    private static async Task<CommissionEarningStatus> BonoAsync(AppDbContext db) =>
        (await db.CommissionEarnings.AsNoTracking().SingleAsync(e => e.Id == "e-member")).Status;

    [Theory]
    [InlineData("refund.created")]
    [InlineData("chargeback.created")]
    public async Task Total_del_pedido_del_alta_dentro_de_14_dias_revierte(string evento)
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 9);

        await AvisarAsync(db, "tx-alta", 199m, evento);

        (await BonoAsync(db)).Should().Be(CommissionEarningStatus.Cancelled);
    }

    [Theory]
    [InlineData("refund.created")]
    [InlineData("chargeback.created")]
    public async Task Despues_de_14_dias_del_cobro_no_revierte(string evento)
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 16);

        await AvisarAsync(db, "tx-alta", 199m, evento);

        (await BonoAsync(db)).Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Un_aviso_parcial_no_revierte()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 3);

        await AvisarAsync(db, "tx-alta", 50m, "refund.created");

        (await BonoAsync(db)).Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task La_devolucion_de_una_renovacion_no_revierte_el_alta()
    {
        await using var db = await SembrarAsync(diasDesdeElAlta: 5, conRenovacion: true);

        await AvisarAsync(db, "tx-renov", 99m, "refund.created");

        (await BonoAsync(db)).Should().Be(CommissionEarningStatus.Pending);
    }
}
