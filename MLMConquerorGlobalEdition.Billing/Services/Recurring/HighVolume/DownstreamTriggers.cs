using Hangfire;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Domain.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.Billing.Services.Recurring.HighVolume;

/// <summary>
/// Stage 4 of the high-volume pipeline.
/// See <see cref="IDownstreamTriggers"/> for the full contract.
/// </summary>
public class DownstreamTriggers : IDownstreamTriggers
{
    private readonly AppDbContext                  _db;
    private readonly IDateTimeProvider             _dateTime;
    private readonly IPushNotificationService      _push;
    private readonly IBackgroundJobClient          _hangfire;
    private readonly ILogger<DownstreamTriggers>   _logger;

    private const string Actor = "downstream-triggers";

    public DownstreamTriggers(
        AppDbContext db,
        IDateTimeProvider dateTime,
        IPushNotificationService push,
        IBackgroundJobClient hangfire,
        ILogger<DownstreamTriggers> logger)
    {
        _db       = db;
        _dateTime = dateTime;
        _push     = push;
        _hangfire = hangfire;
        _logger   = logger;
    }

    public async Task<Result<DownstreamTriggersResult>> DispatchAsync(
        string batchId,
        CancellationToken ct = default)
    {
        var now = _dateTime.Now;
        int rankEntries = 0, commTriggers = 0, pushNotifs = 0;

        // ──────────────────────────────────────────────────────────────────────
        // 1. Rank re-evaluation
        //    For every upline member affected by Applied PointDeltaEvents in this
        //    batch, enqueue a RankEvaluationQueue entry.
        // ──────────────────────────────────────────────────────────────────────

        var appliedEvents = await _db.PointDeltaEvents
            .AsNoTracking()
            .Where(e => e.BatchId == batchId && e.Status == PointDeltaEventStatus.Applied)
            .Select(e => e.MemberId)
            .Distinct()
            .ToListAsync(ct);

        if (appliedEvents.Count > 0)
        {
            // Collect all upline members for all activated downline members.
            // We use the GenealogyTree HierarchyPath to extract upline IDs.
            var downlinePaths = await _db.GenealogyTree
                .AsNoTracking()
                .Where(g => appliedEvents.Contains(g.MemberId))
                .Select(g => new { g.MemberId, g.HierarchyPath })
                .ToListAsync(ct);

            // Build a distinct set of (triggerMemberId → evaluateMemberId) pairs
            var rankQueue = new List<(string TriggerMemberId, string EvaluateMemberId)>();

            foreach (var row in downlinePaths)
            {
                // Solo los GenealogyUpline.EnrollmentLevels mas cercanos; el resto, el barrido nocturno.
                var uplineIds = GenealogyUpline.Closest(row.HierarchyPath, row.MemberId);
                foreach (var uplineId in uplineIds)
                    rankQueue.Add((row.MemberId, uplineId));
            }

            foreach (var (triggerMemberId, evaluateMemberId) in rankQueue.Distinct())
            {
                _db.RankEvaluationQueue.Add(new RankEvaluationQueue
                {
                    TriggerMemberId  = triggerMemberId,
                    EvaluateMemberId = evaluateMemberId,
                    TriggerEvent     = RankEvaluationTrigger.MembershipChange,
                    TriggerDate      = now,
                    IsProcessed      = false,
                    CreatedBy        = Actor,
                    CreationDate     = now
                });
                rankEntries++;
            }

            await _db.SaveChangesAsync(ct);
            _logger.LogInformation(
                "DownstreamTriggers: batch {BatchId} — {Count} rank evaluation entries enqueued.",
                batchId, rankEntries);
        }

        // ──────────────────────────────────────────────────────────────────────
        // 2. Commission triggers
        //    Process unprocessed CommissionTriggerQueue rows; dispatch one
        //    Hangfire job per trigger into the "commissions" queue.
        // ──────────────────────────────────────────────────────────────────────

        var pendingTriggers = await _db.CommissionTriggerQueues
            .Where(t => t.BatchId == batchId && !t.IsProcessed)
            .ToListAsync(ct);

        // Un trabajo por miembro: los dos tipos de disparador de una renovacion ("FastStartBonus" y
        // "BoostBonus") resuelven lo mismo, todo lo retenido de ese miembro. Antes eran dos trabajos que
        // leian dos veces lo mismo.
        foreach (var porMiembro in pendingTriggers.GroupBy(t => t.MemberId))
        {
            var primero = porMiembro.First();
            var tipos   = string.Join("+", porMiembro.Select(t => t.TriggerType).Distinct());
            try
            {
                // Cola "billing": la atiende este mismo servicio, que tiene la implementacion. Sin cola
                // explicita iba a "default", que ningun servidor escucha, y la recompra no liberaba nada.
                var memberId = primero.MemberId;
                var orderId  = primero.OrderId;
                _hangfire.Enqueue<ICommissionTriggerDispatcher>("billing",
                    d => d.DispatchAsync(memberId, orderId, tipos, CancellationToken.None));

                foreach (var trigger in porMiembro)
                {
                    trigger.IsProcessed = true;
                    trigger.ProcessedAt = now;
                    commTriggers++;
                }
            }
            catch (Exception ex)
            {
                foreach (var trigger in porMiembro) trigger.ErrorMessage = ex.Message;
                _logger.LogError(ex,
                    "DownstreamTriggers: failed to enqueue commission trigger for member {MemberId} / type {Type}.",
                    primero.MemberId, tipos);
            }
        }

        if (pendingTriggers.Count > 0)
            await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "DownstreamTriggers: batch {BatchId} — {Count} commission triggers dispatched.",
            batchId, commTriggers);

        // ──────────────────────────────────────────────────────────────────────
        // 3. Push notifications — renewal success for Activated members
        // ──────────────────────────────────────────────────────────────────────

        var activatedMemberIds = await _db.PointDeltaEvents
            .AsNoTracking()
            .Where(e => e.BatchId == batchId
                     && e.EventType == PointDeltaEventType.Activated
                     && e.Status == PointDeltaEventStatus.Applied)
            .Select(e => e.MemberId)
            .Distinct()
            .ToListAsync(ct);

        foreach (var memberId in activatedMemberIds)
        {
            try
            {
                await _push.SendAsync(
                    memberId,
                    "MEMBERSHIP_RENEWED",
                    "Membership Renewed",
                    "Your membership has been successfully renewed. Thank you!",
                    ct);
                pushNotifs++;
            }
            catch (Exception ex)
            {
                // IPushNotificationService contract: implementations must never throw.
                // If one does, we log and continue — do not abort the batch.
                _logger.LogError(ex,
                    "DownstreamTriggers: push notification failed for member {MemberId}.", memberId);
            }
        }

        _logger.LogInformation(
            "DownstreamTriggers: batch {BatchId} — {Count} push notifications enqueued.",
            batchId, pushNotifs);

        return Result<DownstreamTriggersResult>.Success(new DownstreamTriggersResult
        {
            RankQueueEntriesAdded       = rankEntries,
            CommissionTriggersProcessed = commTriggers,
            PushNotificationsEnqueued   = pushNotifs
        });
    }
}
