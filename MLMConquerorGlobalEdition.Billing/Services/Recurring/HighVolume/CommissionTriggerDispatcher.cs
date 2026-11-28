using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.Billing.Services.Recurring.HighVolume;

/// <summary>
/// La recompra exitosa de un miembro libera las segundas mitades del Fast Start Bonus y del Boost Bonus
/// que esperaban por el (plan p. 4 y 8). Antes la interfaz no tenia implementacion y los trabajos se
/// acumulaban en la cola "default", que ningun servidor atiende; ahora DownstreamTriggers los encola en
/// "billing". Los dos tipos de disparador ("FastStartBonus" y "BoostBonus") resuelven lo mismo: todo lo
/// retenido de ese miembro. Idempotente: lo ya resuelto no sigue OnHold.
/// </summary>
public sealed class CommissionTriggerDispatcher : ICommissionTriggerDispatcher
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ILogger<CommissionTriggerDispatcher> _logger;

    public CommissionTriggerDispatcher(AppDbContext db, IDateTimeProvider dateTime, ILogger<CommissionTriggerDispatcher> logger)
    {
        _db = db;
        _dateTime = dateTime;
        _logger = logger;
    }

    public async Task DispatchAsync(string memberId, string orderId, string triggerType, CancellationToken ct = default)
    {
        var r = await new RebillHoldResolver(_db).ResolveAsync(_dateTime.Now, memberId, "rebill-trigger", ct);
        _logger.LogInformation(
            "CommissionTriggerDispatcher: recompra de {MemberId} (pedido {OrderId}, {Type}) — {Released} liberadas por {Amount:N2}, {Expired} vencidas.",
            memberId, orderId, triggerType, r.Released, r.ReleasedAmount, r.Expired);
    }
}
