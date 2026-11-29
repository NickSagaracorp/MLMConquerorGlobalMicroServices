using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Billing;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>Por que un reverso del alta hizo lo que hizo.</summary>
public enum SignupReversalOutcome
{
    /// <summary>Estaba dentro de la ventana y se revisaron todas las comisiones del alta.</summary>
    Reversed,

    /// <summary>El miembro no tiene pedidos: no hay alta que revertir.</summary>
    NoSignupOrder,

    /// <summary>El pedido indicado no es el del alta del miembro (una renovacion, otra compra u otro miembro).</summary>
    NotSignupOrder,

    /// <summary>Pasaron mas de <see cref="SignupCommissionReversal.WindowDays"/> dias desde el cobro: no se revierte nada.</summary>
    OutsideWindow
}

/// <summary>Resultado de un reverso del alta. <see cref="CounterAmount"/> es la suma (negativa) de los contra-asientos.</summary>
public sealed record SignupReversalResult(
    SignupReversalOutcome Outcome,
    string? SignupOrderId,
    DateTime? ChargedAt,
    int Cancelled,
    int CounterEntries,
    decimal CounterAmount,
    IReadOnlyList<string> Skipped);

/// <summary>
/// La UNICA logica de reverso de las comisiones que genero un alta (decision de Nick): la cancelacion de la
/// membresia por el miembro o programada, la devolucion y el contracargo del pedido del alta, y la suspension o
/// terminacion desde el admin revierten las comisiones del alta SOLO dentro de <see cref="WindowDays"/> dias del
/// COBRO; despues no se revierte nada. Tambien la usa la ruta manual del motor.
/// <para>
/// Que revierte: Member Bonus y Builder Bonus de todos los niveles (tambien los tipos por rango con ReverseId = 0),
/// el Fast Start en el que conto el miembro (la primera mitad y todas sus partes retenidas) y, del Boost, la parte
/// retenida de ese miembro y, si sin el ya no se llega a la meta del nivel pagado, el Boost entero.
/// </para>
/// <para>
/// Como: una ganancia Pending u OnHold se cancela en sitio; una ya pagada recibe un contra-asiento negativo Pending que
/// el siguiente payout descuenta (con el tipo de ReverseId si lo tiene y esta activo; con el mismo tipo si ReverseId es 0).
/// Un tipo de reverso apagado (IsActive = 0) apaga el contra-asiento de los tipos que lo usan. Idempotente: lo cancelado
/// no se vuelve a tocar y un contra-asiento existente (sus notas citan la ganancia) no se repite.
/// </para>
/// No guarda: guarda quien llama, junto con la cancelacion o el cambio de estado que lo disparo.
/// </summary>
public sealed class SignupCommissionReversal
{
    /// <summary>Dias desde el cobro del alta en los que se revierten sus comisiones (la misma ventana que la cancelacion).</summary>
    public const int WindowDays = 14;

    /// <summary>Marca en las notas de lo que cancela o contra-asienta este reverso.</summary>
    public const string Marker = "[signup-reversal]";

    public const string DefaultReason = "Signup reversal within 14 days of the charge.";

    /// <summary>Categoria del Boost, el Presidential y el Car (Leadership Bonuses).</summary>
    private const int LeadershipCategoryId = 4;

    private readonly AppDbContext _db;
    private readonly HashSet<string> _done = new(StringComparer.Ordinal);
    private readonly List<string> _skipped = [];
    private int _cancelled, _counterEntries;
    private decimal _counterAmount;

    public SignupCommissionReversal(AppDbContext db) => _db = db;

    /// <summary>Dentro de la ventana: hasta <see cref="WindowDays"/> dias completos despues del cobro.</summary>
    public static bool IsWithinWindow(DateTime chargedAt, DateTime now) => (now - chargedAt).TotalDays <= WindowDays;

    /// <summary>
    /// El pedido del alta: el primero del miembro por fecha (el que crean SignupAmbassador y SignupMember; los
    /// posteriores son renovaciones u otras compras). No depende de la suscripcion: su LastOrderId lo pisa cada
    /// renovacion y un cambio de nivel crea otra suscripcion.
    /// </summary>
    public static Task<Orders?> FindSignupOrderAsync(AppDbContext db, string memberId, CancellationToken ct) =>
        db.Orders.AsNoTracking()
            .Where(o => o.MemberId == memberId && !o.IsDeleted)
            .OrderBy(o => o.OrderDate).ThenBy(o => o.CreationDate).ThenBy(o => o.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Cuando se cobro el alta: la activacion (la suscripcion paso de Pending a Active, que la activacion hace en el
    /// momento en que el dinero esta cobrado: tarjeta, token, cripto confirmada, QR de Entrax pagado o activacion manual
    /// del admin); si no hay rastro, el primer pago cobrado del pedido que no creo el webhook; si tampoco, la fecha del pedido.
    /// </summary>
    public static async Task<DateTime> ChargedAtAsync(AppDbContext db, Orders signupOrder, CancellationToken ct)
    {
        var activatedAt = await db.MembershipStatusHistories.AsNoTracking()
            .Where(h => h.MemberId == signupOrder.MemberId
                     && h.OldStatus == MembershipStatus.Pending
                     && h.NewStatus == MembershipStatus.Active
                     && h.ChangedAt >= signupOrder.OrderDate)
            .OrderBy(h => h.ChangedAt)
            .Select(h => (DateTime?)h.ChangedAt)
            .FirstOrDefaultAsync(ct);
        if (activatedAt.HasValue) return activatedAt.Value;

        var paidAt = await db.PaymentHistories.AsNoTracking()
            .Where(p => p.OrderId == signupOrder.Id
                     && (p.TransactionStatus == PaymentHistoryTransactionStatus.Captured
                         || p.TransactionStatus == PaymentHistoryTransactionStatus.Refunded)
                     && !p.CreatedBy.StartsWith(RefundedMembershipOrders.WebhookActorPrefix))
            .OrderBy(p => p.CreationDate)
            .Select(p => (DateTime?)p.CreationDate)
            .FirstOrDefaultAsync(ct);
        return paidAt ?? signupOrder.OrderDate;
    }

    /// <summary>
    /// Revierte las comisiones del alta de <paramref name="memberId"/> si su cobro fue hace
    /// <see cref="WindowDays"/> dias o menos. Con <paramref name="orderId"/> (una devolucion, un contracargo o la ruta
    /// manual) solo actua si ese pedido es el del alta del miembro. No guarda.
    /// </summary>
    public async Task<SignupReversalResult> ReverseAsync(
        string memberId, string? reason, DateTime now, string actor, CancellationToken ct, string? orderId = null)
    {
        var signupOrder = await FindSignupOrderAsync(_db, memberId, ct);
        if (signupOrder is null)
            return Result(SignupReversalOutcome.NoSignupOrder, null, null);

        if (orderId is not null && orderId != signupOrder.Id)
            return Result(SignupReversalOutcome.NotSignupOrder, signupOrder.Id, null);

        var chargedAt = await ChargedAtAsync(_db, signupOrder, ct);
        if (!IsWithinWindow(chargedAt, now))
            return Result(SignupReversalOutcome.OutsideWindow, signupOrder.Id, chargedAt);

        await ReverseCommissionsAsync(memberId, signupOrder.Id, reason, now, actor, ct);
        return Result(SignupReversalOutcome.Reversed, signupOrder.Id, chargedAt);
    }

    /// <summary>
    /// Revierte todas las comisiones del alta <paramref name="signupOrderId"/> de <paramref name="memberId"/> SIN mirar la
    /// ventana (la decidio quien llama). No guarda.
    /// </summary>
    public async Task<SignupReversalResult> ReverseOrderAsync(
        string memberId, string signupOrderId, string? reason, DateTime now, string actor, CancellationToken ct)
    {
        await ReverseCommissionsAsync(memberId, signupOrderId, reason, now, actor, ct);
        return Result(SignupReversalOutcome.Reversed, signupOrderId, null);
    }

    private SignupReversalResult Result(SignupReversalOutcome outcome, string? orderId, DateTime? chargedAt) =>
        new(outcome, orderId, chargedAt, _cancelled, _counterEntries, _counterAmount, _skipped.ToList());

    private async Task ReverseCommissionsAsync(
        string memberId, string signupOrderId, string? reason, DateTime now, string actor, CancellationToken ct)
    {
        var note = string.IsNullOrWhiteSpace(reason) ? DefaultReason : reason.Trim();

        var types = await _db.CommissionTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct);
        var sponsorIds = types.Values.Where(t => t.IsSponsorBonus).Select(t => t.Id).ToList();
        var fsbIds = types.Values.Where(t => t.IsPaidOnSignup && !t.IsSponsorBonus).Select(t => t.Id).ToList();
        var boostIds = types.Values
            .Where(t => t.CommissionCategoryId == LeadershipCategoryId && t.TriggerOrder > 0
                     && !t.IsPaidOnSignup && !t.ResidualBased && !t.IsSponsorBonus)
            .Select(t => t.Id).ToList();

        // 1. Lo que el alta genero con su pedido: Member Bonus, Builder de todos los niveles y la primera mitad del Fast
        //    Start en la que el miembro fue el segundo recluta.
        var orderTypeIds = sponsorIds.Concat(fsbIds).ToList();
        var direct = await _db.CommissionEarnings
            .Where(e => e.SourceOrderId == signupOrderId
                     && e.SourceMemberId == memberId
                     && e.Amount > 0
                     && orderTypeIds.Contains(e.CommissionTypeId))
            .ToListAsync(ct);

        // 2. Las partes retenidas que esperan a este miembro (Fast Start y Boost). Van sin pedido; las identifica su
        //    SourceMemberId y la fecha limite de la recompra.
        var holdTypeIds = fsbIds.Concat(boostIds).ToList();
        var ownHolds = await _db.CommissionEarnings
            .Where(e => e.SourceMemberId == memberId
                     && e.SourceOrderId == null
                     && e.RebillDeadline != null
                     && e.Amount > 0
                     && holdTypeIds.Contains(e.CommissionTypeId))
            .ToListAsync(ct);

        foreach (var earning in direct.Where(e => sponsorIds.Contains(e.CommissionTypeId)))
            await ReverseEarningAsync(earning, types, note, now, actor, ct);

        // 3. Fast Start: un bono es la primera mitad y sus partes retenidas, escritas juntas (mismo beneficiario, tipo y
        //    EarnedDate). Sin este miembro el par de reclutas no existe: se revierte el bono entero.
        var fsbBonuses = direct.Where(e => fsbIds.Contains(e.CommissionTypeId))
            .Concat(ownHolds.Where(h => fsbIds.Contains(h.CommissionTypeId)))
            .Select(e => (e.BeneficiaryMemberId, e.CommissionTypeId, e.EarnedDate))
            .Distinct()
            .ToList();
        foreach (var bonus in fsbBonuses)
            foreach (var earning in await BonusRowsAsync(bonus, ct))
                await ReverseEarningAsync(earning, types, note, now, actor, ct);

        // 4. Boost: la parte retenida de este miembro siempre; el Boost entero si sin el (ni los ya revertidos por su
        //    alta) no se llega a la meta de altas del nivel que se pago.
        var boostBonuses = ownHolds.Where(h => boostIds.Contains(h.CommissionTypeId))
            .Select(e => (e.BeneficiaryMemberId, e.CommissionTypeId, e.EarnedDate))
            .Distinct()
            .ToList();
        foreach (var bonus in boostBonuses)
        {
            var rows = await BonusRowsAsync(bonus, ct);
            foreach (var hold in rows.Where(r => r.SourceMemberId == memberId && r.RebillDeadline != null))
                await ReverseEarningAsync(hold, types, note, now, actor, ct);

            var goal = types.TryGetValue(bonus.CommissionTypeId, out var type) ? type.NewMembers : 0;
            if (goal <= 0) continue;

            var stillCounted = rows.Count(r => r.RebillDeadline != null
                                            && r.SourceMemberId != memberId
                                            && !(r.Status == CommissionEarningStatus.Cancelled
                                                 && (r.Notes ?? string.Empty).Contains(Marker)));
            if (stillCounted >= goal) continue;

            foreach (var earning in rows)
                await ReverseEarningAsync(earning, types, note, now, actor, ct);
        }
    }

    /// <summary>Las filas de un bono de dos mitades: la primera mitad y sus partes retenidas.</summary>
    private Task<List<CommissionEarning>> BonusRowsAsync(
        (string Beneficiary, int TypeId, DateTime EarnedDate) bonus, CancellationToken ct) =>
        _db.CommissionEarnings
            .Where(e => e.BeneficiaryMemberId == bonus.Beneficiary
                     && e.CommissionTypeId == bonus.TypeId
                     && e.EarnedDate == bonus.EarnedDate
                     && e.Amount > 0)
            .ToListAsync(ct);

    private async Task ReverseEarningAsync(
        CommissionEarning earning, IReadOnlyDictionary<int, CommissionType> types, string note, DateTime now,
        string actor, CancellationToken ct)
    {
        if (!_done.Add(earning.Id)) return;

        switch (earning.Status)
        {
            case CommissionEarningStatus.Pending:
            case CommissionEarningStatus.OnHold:
                earning.Cancel(string.IsNullOrWhiteSpace(earning.Notes)
                    ? $"{Marker} {note}"
                    : $"{earning.Notes} | {Marker} {note}");
                earning.LastUpdateDate = now;
                earning.LastUpdateBy = actor;
                _cancelled++;
                return;

            case CommissionEarningStatus.Paid:
                await AddCounterEntryAsync(earning, types, note, now, actor, ct);
                return;

            default:
                return; // Cancelled: ya no cuenta; nada que revertir.
        }
    }

    private async Task AddCounterEntryAsync(
        CommissionEarning earning, IReadOnlyDictionary<int, CommissionType> types, string note, DateTime now,
        string actor, CancellationToken ct)
    {
        var reference = $"earning {earning.Id}";
        if (await _db.CommissionEarnings.AnyAsync(e => e.BeneficiaryMemberId == earning.BeneficiaryMemberId
                                                    && e.Amount < 0
                                                    && e.Notes != null && e.Notes.Contains(reference), ct)
            || _db.CommissionEarnings.Local.Any(e => e.Amount < 0 && (e.Notes ?? string.Empty).Contains(reference)))
            return;

        types.TryGetValue(earning.CommissionTypeId, out var type);
        var reverseId = type?.ReverseId ?? 0;

        int counterTypeId;
        DateTime paymentDate;
        string? counterOrderId = null;
        if (reverseId > 0)
        {
            if (!types.TryGetValue(reverseId, out var reverseType) || !reverseType.IsActive)
            {
                _skipped.Add($"Earning {earning.Id}: reversal type {reverseId} is inactive or missing; no counter-entry.");
                return;
            }

            // Reverso anterior a esta logica: una fila del tipo de reverso para el mismo pedido y miembro.
            if (earning.SourceOrderId is not null
                && await _db.CommissionEarnings.AnyAsync(e => e.SourceOrderId == earning.SourceOrderId
                                                           && e.SourceMemberId == earning.SourceMemberId
                                                           && e.CommissionTypeId == reverseId, ct))
                return;

            counterTypeId = reverseId;
            paymentDate = now.AddDays(reverseType.PaymentDelayDays);
            // El indice unico (SourceOrderId, CommissionTypeId) admite una fila por pedido y tipo.
            if (earning.SourceOrderId is not null
                && !_db.CommissionEarnings.Local.Any(e => e.SourceOrderId == earning.SourceOrderId
                                                       && e.CommissionTypeId == reverseId))
                counterOrderId = earning.SourceOrderId;
        }
        else
        {
            // Sin tipo de reverso (Builder por rango, Fast Start, Boost): ganancia negativa del mismo tipo, sin pedido
            // para no chocar con el indice unico de la original.
            counterTypeId = earning.CommissionTypeId;
            paymentDate = now;
        }

        await _db.CommissionEarnings.AddAsync(new CommissionEarning
        {
            BeneficiaryMemberId = earning.BeneficiaryMemberId,
            SourceMemberId      = earning.SourceMemberId,
            SourceOrderId       = counterOrderId,
            CommissionTypeId    = counterTypeId,
            Amount              = -earning.Amount,
            Status              = CommissionEarningStatus.Pending,
            EarnedDate          = now,
            PaymentDate         = paymentDate,
            PeriodDate          = now.Date,
            Notes               = $"Reversal of {reference} {Marker} {note}",
            CreatedBy           = actor,
            CreationDate        = now,
            LastUpdateDate      = now
        }, ct);
        _counterEntries++;
        _counterAmount -= earning.Amount;
    }
}
