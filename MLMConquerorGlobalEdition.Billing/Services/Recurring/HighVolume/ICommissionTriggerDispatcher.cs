namespace MLMConquerorGlobalEdition.Billing.Services.Recurring.HighVolume;

/// <summary>
/// Dispatch interface invoked by DownstreamTriggers (Stage 4) to enqueue commission
/// calculation jobs into the "commissions" Hangfire queue.
///
/// Implementada en Billing (<see cref="CommissionTriggerDispatcher"/>) y encolada en "billing":
/// la recompra libera las segundas mitades retenidas del miembro.
///
/// Supported TriggerTypes:
///   - "FastStartBonus" y "BoostBonus": liberan lo retenido que esperaba la recompra de ese miembro.
/// </summary>
public interface ICommissionTriggerDispatcher
{
    /// <summary>
    /// Dispatches a commission calculation for the given member and order.
    /// Invoked via Hangfire background job; must be idempotent.
    /// </summary>
    Task DispatchAsync(
        string memberId,
        string orderId,
        string triggerType,
        CancellationToken ct = default);
}
