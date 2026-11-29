using Hangfire;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Billing;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.SignupAPI.Jobs;

/// <summary>
/// Nightly HangFire job (0 1 * * * — 01:00 hora de Nueva York; "hoy" es el dia de Nueva York).
/// Finds subscriptions with a future CancellationDate that has now been reached
/// and finalises the cancellation: flips status to Cancelled, marks the member
/// Inactive, and reverses all MemberStatisticEntity values up the sponsor chain.
/// </summary>
[Queue("signups")]
public class ProcessScheduledCancellationsJob
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;

    public ProcessScheduledCancellationsJob(AppDbContext db, IDateTimeProvider dateTime)
    {
        _db = db;
        _dateTime = dateTime;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var today = _dateTime.Now.Date;

        // Find subscriptions whose scheduled cancellation date has arrived
        // but whose status has not yet been flipped to Cancelled.
        var due = await _db.MembershipSubscriptions
            .Where(s => s.CancellationDate.HasValue
                     && s.CancellationDate.Value.Date <= today
                     && s.SubscriptionStatus != MembershipStatus.Cancelled
                     && s.SubscriptionStatus != MembershipStatus.Expired)
            .ToListAsync(ct);

        if (due.Count == 0) return;

        var memberIds = due.Select(s => s.MemberId).Distinct().ToList();
        var now = _dateTime.Now;

        // Bulk-load everything needed to avoid N+1 queries
        var members = await _db.MemberProfiles
            .Where(m => memberIds.Contains(m.MemberId))
            .ToListAsync(ct);

        var genealogyNodes = await _db.GenealogyTree
            .AsNoTracking()
            .Where(g => memberIds.Contains(g.MemberId))
            .ToListAsync(ct);

        var memberStats = await _db.MemberStatistics
            .Where(s => memberIds.Contains(s.MemberId))
            .ToListAsync(ct);

        // Collect all ancestor IDs across all cancelled members to load in one shot
        var allAncestorIds = genealogyNodes
            .SelectMany(g => g.HierarchyPath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(id => id != g.MemberId))
            .Distinct()
            .ToList();

        var allAncestorStats = allAncestorIds.Count > 0
            ? await _db.MemberStatistics
                .Where(s => allAncestorIds.Contains(s.MemberId))
                .ToListAsync(ct)
            : new List<Domain.Entities.Member.MemberStatisticEntity>();

        var ancestorStatsDict = allAncestorStats.ToDictionary(s => s.MemberId);
        var membersDict = members.ToDictionary(m => m.MemberId);
        var genealogyDict = genealogyNodes.ToDictionary(g => g.MemberId);

        var statusHistories = new List<MemberStatusHistory>();

        foreach (var subscription in due)
        {
            var memberId = subscription.MemberId;

            // Flip subscription
            subscription.SubscriptionStatus = MembershipStatus.Cancelled;
            subscription.EndDate = now;
            subscription.IsAutoRenew = false;
            // Una retenida por el admin deja de estarlo; si no, reactivar la cuenta la contaria como
            // suya. Su cobro parado por retencion se vuelve a sellar como cancelado (StopForSubscriptionsAsync, abajo).
            subscription.HeldByAccountStatus = null;
            subscription.LastUpdateBy = "system";

            // Flip member account status
            if (membersDict.TryGetValue(memberId, out var member)
                && member.Status != MemberAccountStatus.Inactive)
            {
                var prev = member.Status;
                member.Status = MemberAccountStatus.Inactive;
                member.LastUpdateDate = now;

                statusHistories.Add(new MemberStatusHistory
                {
                    MemberId = memberId,
                    OldStatus = prev,
                    NewStatus = MemberAccountStatus.Inactive,
                    Reason = "Scheduled membership cancellation processed.",
                    ChangedAt = now,
                    CreatedBy = "system",
                    CreationDate = now
                });
            }

            // Reverse stat propagation. Los puntos los resta MembershipPointsDeltas (interceptor) si la
            // suscripcion pasa de Active a Cancelled; aqui solo el tamano del equipo y los patrocinados.
            if (!genealogyDict.TryGetValue(memberId, out var genealogyNode)) continue;

            var uplineIds = genealogyNode.HierarchyPath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(id => id != memberId)
                .ToList();

            foreach (var uplineId in uplineIds)
            {
                if (!ancestorStatsDict.TryGetValue(uplineId, out var uplineStat)) continue;

                uplineStat.EnrollmentTeamSize = Math.Max(0, uplineStat.EnrollmentTeamSize - 1);

                if (uplineId == genealogyNode.ParentMemberId)
                    uplineStat.QualifiedSponsoredMembers = Math.Max(0, uplineStat.QualifiedSponsoredMembers - 1);
            }
        }

        if (statusHistories.Count > 0)
            await _db.MemberStatusHistories.AddRangeAsync(statusHistories, ct);

        // El motor de renovación no debe volver a cobrar estas membresías.
        await MembershipBillingStops.StopForSubscriptionsAsync(_db, due.Select(s => s.Id).ToList(),
            MembershipBillingStops.ReasonMembershipCancelled, now, "system", ct);

        // Las comisiones del alta de cada miembro cancelado, solo dentro de los 14 dias del cobro (la misma logica que la
        // cancelacion inmediata, la devolucion, el contracargo y el admin).
        foreach (var memberId in memberIds)
            await new SignupCommissionReversal(_db).ReverseAsync(
                memberId, "Scheduled cancellation within 14-day window.", now, "system", ct);

        await _db.SaveChangesAsync(ct);
    }
}
