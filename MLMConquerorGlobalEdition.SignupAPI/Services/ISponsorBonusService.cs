namespace MLMConquerorGlobalEdition.SignupAPI.Services;

public interface ISponsorBonusService
{
    /// <summary>
    /// Creates a sponsor bonus CommissionEarning for the sponsor of a newly completed signup.
    /// Idempotent — silently skips if already recorded for the same order.
    /// Does NOT call SaveChangesAsync; the caller is responsible for persisting.
    /// </summary>
    Task ComputeAsync(
        string? sponsorMemberId,
        string newMemberId,
        string orderId,
        decimal orderTotal,
        string createdBy,
        DateTime now,
        CancellationToken ct);

    /// <summary>
    /// Reverses ALL the commissions of a signup order (Member, Builder of every level, Fast Start and Boost) with the
    /// shared SignupCommissionReversal logic, without checking the 14-day window (the caller decides it).
    /// - Pending / OnHold commission -> cancelled in place.
    /// - Paid commission             -> new negative-amount CommissionEarning (ReverseId, or the same type when it has none).
    /// Does NOT call SaveChangesAsync; the caller is responsible for persisting.
    /// </summary>
    Task TryReverseAsync(
        string cancelledMemberId,
        string signupOrderId,
        string? reason,
        DateTime now,
        string actorId,
        CancellationToken ct);
}
