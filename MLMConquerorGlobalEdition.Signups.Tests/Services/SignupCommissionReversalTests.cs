using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Services;

/// <summary>
/// La logica unica del reverso del alta (decision de Nick): todas las comisiones del alta, solo dentro de los 14 dias
/// del cobro; Pending/OnHold se cancelan y lo pagado recibe un contra-asiento; idempotente.
/// </summary>
public class SignupCommissionReversalTests
{
    private static readonly DateTime Ahora = new(2026, 3, 20, 12, 0, 0);
    private const string Miembro = "AMB-NUEVO";
    private const string Otro = "AMB-OTRO";
    private const string Sponsor = "AMB-SPONSOR";
    private const string Upline = "AMB-UPLINE";
    private const string Pedido = "ord-alta";

    // Tipos como en la base: Member Elite 2 (reverso 30), Builder Elite 34 (reverso 42), Builder Elite por rango 50
    // (ReverseId 0), Fast Start 4 (ReverseId 0), Boost Gold 26 (meta 6) y Platinum 27, reversos 30 y 42.
    private static async Task<AppDbContext> SembrarAsync(DateTime? fechaPedido = null, bool reversosActivos = true)
    {
        var db = InMemoryDbHelper.Create();
        db.CommissionTypes.AddRange(
            Tipo(2, 1, sponsor: true, reverseId: 30),
            Tipo(34, 6, sponsor: true, reverseId: 42),
            Tipo(50, 6, sponsor: true),
            Tipo(4, 2, onSignup: true, triggerOrder: 1),
            Tipo(26, 4, triggerOrder: 1, newMembers: 6, delay: 15),
            Tipo(30, 5, activo: reversosActivos),
            Tipo(42, 5, activo: reversosActivos));
        db.Orders.Add(new Orders
        {
            Id = Pedido, MemberId = Miembro, OrderDate = fechaPedido ?? Ahora.AddDays(-3), Status = OrderStatus.Completed,
            TotalAmount = 199m, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static CommissionType Tipo(int id, int categoria, bool sponsor = false, bool onSignup = false,
        int triggerOrder = 0, int newMembers = 0, int reverseId = 0, bool activo = true, int delay = 4) => new()
    {
        Id = id, Name = $"Tipo {id}", CommissionCategoryId = categoria, IsActive = activo, IsSponsorBonus = sponsor,
        IsPaidOnSignup = onSignup, TriggerOrder = triggerOrder, NewMembers = newMembers, ReverseId = reverseId,
        PaymentDelayDays = delay, Amount = 40m, CreatedBy = "seed"
    };

    private static CommissionEarning Ganancia(int tipo, decimal monto, CommissionEarningStatus estado,
        string beneficiario = Sponsor, string? origen = Miembro, string? pedido = Pedido, DateTime? ganada = null,
        DateTime? limite = null, string? notas = null) => new()
    {
        BeneficiaryMemberId = beneficiario, SourceMemberId = origen, SourceOrderId = pedido, CommissionTypeId = tipo,
        Amount = monto, Status = estado, EarnedDate = ganada ?? Ahora.AddDays(-3), PaymentDate = Ahora.AddDays(1),
        RebillDeadline = limite, Notes = notas, CreatedBy = "seed"
    };

    private static Task<SignupReversalResult> RevertirAsync(AppDbContext db, string? pedido = null) =>
        new SignupCommissionReversal(db).ReverseAsync(Miembro, "Cancelled by member", Ahora, "actor",
            CancellationToken.None, orderId: pedido);

    [Fact]
    public async Task Pendientes_del_Member_y_del_Builder_de_todos_los_niveles_se_cancelan()
    {
        await using var db = await SembrarAsync();
        db.CommissionEarnings.AddRange(
            Ganancia(2, 40m, CommissionEarningStatus.Pending),
            Ganancia(34, 60m, CommissionEarningStatus.Pending, beneficiario: Upline),
            Ganancia(50, 25m, CommissionEarningStatus.Pending, beneficiario: "AMB-RANGO"));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.Outcome.Should().Be(SignupReversalOutcome.Reversed);
        r.Cancelled.Should().Be(3);
        db.CommissionEarnings.Should().HaveCount(3)
            .And.OnlyContain(e => e.Status == CommissionEarningStatus.Cancelled && e.Notes!.Contains(SignupCommissionReversal.Marker));
    }

    [Fact]
    public async Task Pagado_con_tipo_de_reverso_recibe_el_negativo_del_tipo_de_reverso()
    {
        await using var db = await SembrarAsync();
        var pagada = Ganancia(2, 40m, CommissionEarningStatus.Paid);
        db.CommissionEarnings.Add(pagada);
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.CounterEntries.Should().Be(1);
        r.CounterAmount.Should().Be(-40m);
        var negativo = db.CommissionEarnings.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(30);
        negativo.SourceOrderId.Should().Be(Pedido);
        negativo.BeneficiaryMemberId.Should().Be(Sponsor);
        negativo.Status.Should().Be(CommissionEarningStatus.Pending);
        negativo.Notes.Should().Contain($"earning {pagada.Id}");
        db.CommissionEarnings.Single(e => e.Id == pagada.Id).Status.Should().Be(CommissionEarningStatus.Paid);
    }

    [Fact]
    public async Task Builder_por_rango_pagado_sin_ReverseId_recibe_el_negativo_del_mismo_tipo()
    {
        await using var db = await SembrarAsync();
        db.CommissionEarnings.Add(Ganancia(50, 25m, CommissionEarningStatus.Paid, beneficiario: "AMB-RANGO"));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.CounterEntries.Should().Be(1);
        var negativo = db.CommissionEarnings.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(50);
        negativo.Amount.Should().Be(-25m);
        negativo.BeneficiaryMemberId.Should().Be("AMB-RANGO");
        // Sin pedido: el indice unico (SourceOrderId, CommissionTypeId) es de la original.
        negativo.SourceOrderId.Should().BeNull();
        negativo.SourceMemberId.Should().Be(Miembro);
    }

    [Fact]
    public async Task Correrlo_dos_veces_no_revierte_dos_veces()
    {
        await using var db = await SembrarAsync();
        db.CommissionEarnings.AddRange(
            Ganancia(2, 40m, CommissionEarningStatus.Paid),
            Ganancia(34, 60m, CommissionEarningStatus.Pending, beneficiario: Upline),
            Ganancia(50, 25m, CommissionEarningStatus.Paid, beneficiario: "AMB-RANGO"));
        await db.SaveChangesAsync();

        await RevertirAsync(db);
        await db.SaveChangesAsync();
        var segunda = await RevertirAsync(db);
        await db.SaveChangesAsync();

        segunda.Cancelled.Should().Be(0);
        segunda.CounterEntries.Should().Be(0);
        db.CommissionEarnings.Count(e => e.Amount < 0).Should().Be(2);
        db.CommissionEarnings.Sum(e => e.Status == CommissionEarningStatus.Cancelled ? 0m : e.Amount).Should().Be(0m);
    }

    [Fact]
    public async Task Un_reverso_anterior_a_esta_logica_cuenta_como_hecho()
    {
        await using var db = await SembrarAsync();
        db.CommissionEarnings.AddRange(
            Ganancia(2, 40m, CommissionEarningStatus.Paid),
            Ganancia(30, -40m, CommissionEarningStatus.Pending));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.CounterEntries.Should().Be(0);
    }

    [Fact]
    public async Task Tipo_de_reverso_apagado_no_crea_el_contra_asiento()
    {
        await using var db = await SembrarAsync(reversosActivos: false);
        db.CommissionEarnings.Add(Ganancia(2, 40m, CommissionEarningStatus.Paid));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.CounterEntries.Should().Be(0);
        r.Skipped.Should().ContainSingle().Which.Should().Contain("inactive");
    }

    [Fact]
    public async Task Fast_Start_donde_fue_el_segundo_recluta_se_revierte_entero()
    {
        await using var db = await SembrarAsync();
        var ganada = Ahora.AddDays(-3);
        db.CommissionEarnings.AddRange(
            Ganancia(4, 75m, CommissionEarningStatus.Pending, ganada: ganada),
            Ganancia(4, 37.5m, CommissionEarningStatus.OnHold, origen: Otro, pedido: null, ganada: ganada, limite: Ahora.AddDays(40), notas: "rebill-50pct"),
            Ganancia(4, 37.5m, CommissionEarningStatus.OnHold, pedido: null, ganada: ganada, limite: Ahora.AddDays(40), notas: "rebill-50pct"));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.Cancelled.Should().Be(3);
        db.CommissionEarnings.Should().OnlyContain(e => e.Status == CommissionEarningStatus.Cancelled);
        db.CommissionEarnings.Single(e => e.SourceMemberId == Otro).Notes.Should().StartWith("rebill-50pct | ");
    }

    [Fact]
    public async Task Fast_Start_donde_fue_el_primer_recluta_se_encuentra_por_su_parte_retenida()
    {
        await using var db = await SembrarAsync();
        var ganada = Ahora.AddDays(-1);
        db.CommissionEarnings.AddRange(
            // La primera mitad la genero el alta del otro (su pedido); la parte retenida del miembro la liga.
            Ganancia(4, 75m, CommissionEarningStatus.Paid, origen: Otro, pedido: "ord-otro", ganada: ganada),
            Ganancia(4, 37.5m, CommissionEarningStatus.OnHold, origen: Otro, pedido: null, ganada: ganada, limite: Ahora.AddDays(40)),
            Ganancia(4, 37.5m, CommissionEarningStatus.OnHold, pedido: null, ganada: ganada, limite: Ahora.AddDays(40)),
            // Otro Fast Start del mismo sponsor, de otra fecha y sin el miembro: no se toca.
            Ganancia(4, 75m, CommissionEarningStatus.Pending, origen: "AMB-X", pedido: "ord-x", ganada: Ahora.AddDays(-60)));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.Cancelled.Should().Be(2);
        r.CounterEntries.Should().Be(1);
        var negativo = db.CommissionEarnings.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(4);
        negativo.Amount.Should().Be(-75m);
        db.CommissionEarnings.Single(e => e.SourceOrderId == "ord-x").Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Boost_cancela_la_parte_del_miembro_y_conserva_el_bono_si_aun_llega_a_la_meta()
    {
        await using var db = await SembrarAsync();
        var ganada = Ahora.AddDays(-1);
        db.CommissionEarnings.Add(Ganancia(26, 300m, CommissionEarningStatus.Pending, beneficiario: Upline, origen: null, pedido: null, ganada: ganada));
        // Siete contados con meta 6: sin el miembro quedan 6.
        foreach (var id in new[] { Miembro, "B1", "B2", "B3", "B4", "B5", "B6" })
            db.CommissionEarnings.Add(Ganancia(26, 42.85m, CommissionEarningStatus.OnHold, beneficiario: Upline, origen: id, pedido: null, ganada: ganada, limite: Ahora.AddDays(40)));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.Cancelled.Should().Be(1);
        db.CommissionEarnings.Single(e => e.SourceMemberId == Miembro).Status.Should().Be(CommissionEarningStatus.Cancelled);
        db.CommissionEarnings.Single(e => e.SourceMemberId == null).Status.Should().Be(CommissionEarningStatus.Pending);
        db.CommissionEarnings.Count(e => e.Status == CommissionEarningStatus.OnHold).Should().Be(6);
    }

    [Fact]
    public async Task Boost_que_ya_no_llega_a_la_meta_se_revierte_entero()
    {
        await using var db = await SembrarAsync();
        var ganada = Ahora.AddDays(-1);
        db.CommissionEarnings.Add(Ganancia(26, 300m, CommissionEarningStatus.Paid, beneficiario: Upline, origen: null, pedido: null, ganada: ganada));
        foreach (var id in new[] { Miembro, "B1", "B2", "B3", "B4", "B5" })
            db.CommissionEarnings.Add(Ganancia(26, 50m, CommissionEarningStatus.OnHold, beneficiario: Upline, origen: id, pedido: null, ganada: ganada, limite: Ahora.AddDays(40)));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);
        await db.SaveChangesAsync();

        r.Cancelled.Should().Be(6);
        r.CounterEntries.Should().Be(1);
        var negativo = db.CommissionEarnings.Single(e => e.Amount < 0);
        negativo.CommissionTypeId.Should().Be(26);
        negativo.Amount.Should().Be(-300m);
        negativo.BeneficiaryMemberId.Should().Be(Upline);
    }

    [Fact]
    public async Task Fuera_de_los_14_dias_del_cobro_no_revierte_nada()
    {
        await using var db = await SembrarAsync(fechaPedido: Ahora.AddDays(-15));
        db.CommissionEarnings.Add(Ganancia(2, 40m, CommissionEarningStatus.Pending));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.Outcome.Should().Be(SignupReversalOutcome.OutsideWindow);
        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task El_dia_14_completo_aun_revierte()
    {
        await using var db = await SembrarAsync(fechaPedido: Ahora.AddDays(-14));
        db.CommissionEarnings.Add(Ganancia(2, 40m, CommissionEarningStatus.Pending));
        await db.SaveChangesAsync();

        (await RevertirAsync(db)).Outcome.Should().Be(SignupReversalOutcome.Reversed);
    }

    [Fact]
    public async Task La_ventana_se_cuenta_desde_la_activacion_y_no_desde_la_fecha_del_pedido()
    {
        // Cripto o Entrax: el pedido se creo hace 20 dias y el cobro (la activacion) llego hace 5.
        await using var db = await SembrarAsync(fechaPedido: Ahora.AddDays(-20));
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = Miembro, SubscriptionId = "sub-1", MembershipLevelId = 3, OldStatus = MembershipStatus.Pending,
            NewStatus = MembershipStatus.Active, ChangedAt = Ahora.AddDays(-5), CreatedBy = "seed"
        });
        db.CommissionEarnings.Add(Ganancia(2, 40m, CommissionEarningStatus.Pending));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.Outcome.Should().Be(SignupReversalOutcome.Reversed);
        r.ChargedAt.Should().Be(Ahora.AddDays(-5));
        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Cancelled);
    }

    [Fact]
    public async Task Sin_activacion_registrada_la_ventana_se_cuenta_desde_el_pago_cobrado()
    {
        await using var db = await SembrarAsync(fechaPedido: Ahora.AddDays(-20));
        var pago = new PaymentHistory
        {
            OrderId = Pedido, MemberId = Miembro, Amount = 199m, GatewayName = "Entrax",
            TransactionStatus = PaymentHistoryTransactionStatus.Captured, CreatedBy = "entrax"
        };
        db.PaymentHistories.Add(pago);
        await db.SaveChangesAsync();
        // La auditoria pone CreationDate al guardar; al modificar ya no la toca.
        pago.CreationDate = Ahora.AddDays(-2);
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.ChargedAt.Should().Be(Ahora.AddDays(-2));
        r.Outcome.Should().Be(SignupReversalOutcome.Reversed);
    }

    [Fact]
    public async Task Un_pedido_que_no_es_el_del_alta_no_revierte_nada()
    {
        await using var db = await SembrarAsync();
        db.Orders.Add(new Orders
        {
            Id = "ord-renovacion", MemberId = Miembro, OrderDate = Ahora.AddDays(-1), Status = OrderStatus.Paid, CreatedBy = "seed"
        });
        db.CommissionEarnings.Add(Ganancia(2, 40m, CommissionEarningStatus.Pending));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db, pedido: "ord-renovacion");

        r.Outcome.Should().Be(SignupReversalOutcome.NotSignupOrder);
        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task No_toca_comisiones_de_otros_miembros_ni_de_otros_pedidos()
    {
        await using var db = await SembrarAsync();
        db.CommissionEarnings.AddRange(
            Ganancia(2, 40m, CommissionEarningStatus.Pending, origen: Otro, pedido: "ord-otro"),
            Ganancia(2, 40m, CommissionEarningStatus.Pending, pedido: "ord-otro"));
        await db.SaveChangesAsync();

        var r = await RevertirAsync(db);

        r.Cancelled.Should().Be(0);
        db.CommissionEarnings.Should().OnlyContain(e => e.Status == CommissionEarningStatus.Pending);
    }
}
