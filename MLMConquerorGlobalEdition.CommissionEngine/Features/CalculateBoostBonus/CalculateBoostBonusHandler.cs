using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;

public class CalculateBoostBonusHandler
    : IRequestHandler<CalculateBoostBonusCommand, Result<CalculationResultResponse>>
{
    // Only Elite (3) and Turbo (4) signups count toward Boost Bonus thresholds.
    private static readonly int[] EligibleMembershipLevels = [3, 4];

    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;

    public CalculateBoostBonusHandler(AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateBoostBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;

        // Comp plan: week runs Monday–Sunday
        var weekStart = command.PeriodDate.HasValue
            ? command.PeriodDate.Value.Date
            : now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
        var weekEnd = weekStart.AddDays(7);

        // Boost types: Gold ($600 / 6 members) and Platinum ($1,200 / 12 members).
        // Ordered ascending by LifeTimeRank so the Gold walk always happens before the Platinum walk.
        var boostTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && !t.IsPaidOnSignup && !t.ResidualBased
                     && !t.IsSponsorBonus && t.TriggerOrder > 0)
            .OrderBy(t => t.LifeTimeRank)
            .ThenBy(t => t.NewMembers)
            .ToListAsync(ct);

        if (boostTypes.Count == 0)
            return Result<CalculationResultResponse>.Failure(
                "NO_BOOST_TYPES", "No active Boost Bonus commission types configured.");

        var alreadyRan = await _db.CommissionEarnings
            .AnyAsync(e => boostTypes.Select(t => t.Id).Contains(e.CommissionTypeId)
                        && e.PeriodDate.HasValue && e.PeriodDate.Value.Date == weekStart, ct);
        // Tambien cuenta como calculado un periodo que ya corrio sin pagar a nadie (CommissionPeriodRun):
        // antes no dejaba rastro y el barrido lo recalculaba completo cada vez.
        alreadyRan = alreadyRan || await _db.CommissionPeriodRuns
            .AnyAsync(r => r.Bonus == CommissionPeriodRun.Boost && r.PeriodStart == weekStart, ct);

        if (alreadyRan)
            return Result<CalculationResultResponse>.Failure(
                "ALREADY_CALCULATED",
                $"Boost Bonus for week starting {weekStart:yyyy-MM-dd} was already calculated.");

        // ── Step 1: New Elite/Turbo members enrolled this week ─────────────────
        var eligibleNewMemberIds = await (
            from mp in _db.MemberProfiles.AsNoTracking()
            join o  in _db.Orders.AsNoTracking()       on mp.MemberId  equals o.MemberId
            join od in _db.OrderDetails.AsNoTracking() on o.Id         equals od.OrderId
            join p  in _db.Products.AsNoTracking()     on od.ProductId equals p.Id
            where mp.EnrollDate >= weekStart
               && mp.EnrollDate < weekEnd
               && o.Status == OrderStatus.Completed
               && p.MembershipLevelId.HasValue
               && EligibleMembershipLevels.Contains(p.MembershipLevelId!.Value)
            select mp.MemberId
        ).Distinct().ToListAsync(ct);

        if (eligibleNewMemberIds.Count == 0)
        {
            await MarcarPeriodoAsync(weekStart, weekEnd, 0, 0m, now, ct);
            return Result<CalculationResultResponse>.Success(new CalculationResultResponse
            {
                CommissionType          = "BoostBonus",
                RecordsCreated          = 0,
                TotalAmountCalculated   = 0,
                PeriodDate              = weekStart,
                SkippedReasons          = ["No Elite/Turbo enrollments this week."]
            });
        }

        // Fecha de alta de cada miembro nuevo: de ella sale la fecha limite de su recompra.
        var enrollDates = await _db.MemberProfiles.AsNoTracking()
            .Where(m => eligibleNewMemberIds.Contains(m.MemberId))
            .Select(m => new { m.MemberId, m.EnrollDate })
            .ToDictionaryAsync(m => m.MemberId, m => m.EnrollDate, ct);

        // ── Step 2: Enrollment tree paths for new members ──────────────────────
        var newMemberPaths = await _db.GenealogyTree
            .AsNoTracking()
            .Where(g => eligibleNewMemberIds.Contains(g.MemberId))
            .Select(g => new { g.MemberId, g.HierarchyPath })
            .ToDictionaryAsync(g => g.MemberId, g => g.HierarchyPath, ct);

        // ── Step 3: Lifetime rank SortOrder per ambassador ─────────────────────
        // Comp plan: eligibility uses lifetime rank (highest ever achieved), not current rank.
        var ambassadorLifetimeRanks = await _db.MemberRankHistories
            .AsNoTracking()
            .Join(_db.RankDefinitions.AsNoTracking(),
                  h => h.RankDefinitionId, d => d.Id,
                  (h, d) => new { h.MemberId, d.SortOrder })
            .GroupBy(x => x.MemberId)
            .Select(g => new { MemberId = g.Key, LifetimeRank = g.Max(x => x.SortOrder) })
            .ToDictionaryAsync(x => x.MemberId, x => x.LifetimeRank, ct);

        // ── Step 4: Build per-tier credit maps ─────────────────────────────────
        //
        // Walk rule per new member (single upward pass, stops when all tiers are filled):
        //
        //  1. Find the first ancestor with rank >= the lowest unfilled tier.
        //  2. Credit that ancestor in EVERY unfilled tier their rank covers: a Platinum (or
        //     higher) who is the first such ancestor counts the signup for Gold AND Platinum.
        //  3. If their rank only covers lower tier(s) (Gold but not Platinum), continue walking
        //     strictly ABOVE them: the first Platinum-or-higher above gets the Platinum credit.
        //
        // A signup credits at most one person per tier. Each upline is then paid only the
        // highest tier they reach in the week (Step 5).

        // commTypeId → { uplineId → [(newMemberId, legId)] }
        var tierCreditMaps = boostTypes.ToDictionary(
            t => t.Id,
            _ => new Dictionary<string, List<(string NewMemberId, string LegId)>>());

        var skipped = new List<string>();

        foreach (var newMemberId in eligibleNewMemberIds)
        {
            if (!newMemberPaths.TryGetValue(newMemberId, out var path) || string.IsNullOrEmpty(path))
            {
                skipped.Add($"{newMemberId}: no enrollment tree path found.");
                continue;
            }

            // segments = ["ROOT", "A", "B", ..., "newMemberId"]
            var segments    = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int searchStart = segments.Length - 2; // direct parent of new member
            int tierIdx     = 0;                   // next unfilled tier index
            bool anyCredited = false;

            while (tierIdx < boostTypes.Count && searchStart >= 0)
            {
                var requiredTier = boostTypes[tierIdx]; // lowest unfilled tier
                string creditedUpline = string.Empty;
                string legId          = string.Empty;
                int    foundIndex     = -1;

                for (int i = searchStart; i >= 0; i--)
                {
                    var ancestorId = segments[i];
                    if (ambassadorLifetimeRanks.TryGetValue(ancestorId, out var rank)
                        && rank >= requiredTier.LifeTimeRank)
                    {
                        creditedUpline = ancestorId;
                        legId          = segments[i + 1];
                        foundIndex     = i;

                        // Find the HIGHEST tier this ancestor qualifies for.
                        // Tiers are ordered ascending — iterate forward from tierIdx.
                        int highestTierIdx = tierIdx;
                        for (int t = tierIdx + 1; t < boostTypes.Count; t++)
                        {
                            if (rank >= boostTypes[t].LifeTimeRank)
                                highestTierIdx = t;
                            else
                                break;
                        }

                        // Credit them in every unfilled tier their rank covers (Gold and Platinum for a
                        // Platinum-or-higher first ancestor; only Platinum if a Gold was found below).
                        for (int t = tierIdx; t <= highestTierIdx; t++)
                        {
                            var creditedTier = boostTypes[t];
                            if (!tierCreditMaps[creditedTier.Id].TryGetValue(creditedUpline, out var list))
                                tierCreditMaps[creditedTier.Id][creditedUpline] = list = [];
                            list.Add((NewMemberId: newMemberId, LegId: legId));
                        }

                        // Advance past all credited tiers and continue strictly ABOVE this ancestor.
                        tierIdx     = highestTierIdx + 1;
                        searchStart = foundIndex - 1;
                        anyCredited = true;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(creditedUpline))
                    break; // tree exhausted for this tier
            }

            if (!anyCredited)
                skipped.Add($"{newMemberId}: no Gold/Platinum rank upline found in enrollment tree.");
        }

        // ── Step 5: Qualify each tier and pay only the highest per upline ───────
        //
        // Each tier is qualified on its own credits and its own 50% leg cap. If the same
        // upline reaches more than one tier in the week, only the highest is paid (plan p. 8:
        // "If both levels are met, you are paid on the higher level").

        var earnings = new List<CommissionEarning>();
        var best = new Dictionary<string, (CommissionType Type, List<string> Counted, decimal Total)>();

        foreach (var commType in boostTypes)
        {
            var creditMap = tierCreditMaps[commType.Id];

            foreach (var (uplineId, credits) in creditMap)
            {
                var counted = CountedMembers(credits, commType.NewMembers, commType.MaxEnrollmentTeamPointsPerBranch);
                var capped  = counted.Count;

                if (commType.NewMembers > 0 && capped < commType.NewMembers)
                {
                    var breakdown = string.Join(", ",
                        credits.GroupBy(c => c.LegId).Select(g => $"leg {g.Key}={g.Count()}"));
                    skipped.Add(
                        $"{uplineId}: {credits.Count} credits but {commType.Name} threshold not met ({breakdown}).");
                    continue;
                }

                var totalAmount = commType.ActiveAmount
                    ?? Math.Round(capped * commType.Percentage / 100m, 2);
                if (totalAmount <= 0)
                {
                    skipped.Add($"{uplineId}: calculated amount is 0 for {commType.Name}.");
                    continue;
                }

                // Tiers go in ascending order: a higher tier reached replaces the lower one.
                if (best.TryGetValue(uplineId, out var lower))
                    skipped.Add($"{uplineId}: reached {lower.Type.Name} and {commType.Name}; paid on the higher level.");
                best[uplineId] = (commType, counted, totalAmount);
            }
        }

        foreach (var (uplineId, (commType, counted, totalAmount)) in best)
        {
            var half      = Math.Round(totalAmount / 2, 2);
            var remainder = totalAmount - half;

            earnings.Add(MakeEarning(uplineId, commType, half, now, weekStart));

            // La otra mitad, retenida y repartida entre los miembros que contaron en el nivel pagado: cada
            // parte se libera con la recompra del mes siguiente de su miembro, con 14 dias de gracia (plan p. 8).
            earnings.AddRange(RebillHolds.Hold(
                uplineId, commType.Id, remainder,
                counted.Select(id => (id, enrollDates.TryGetValue(id, out var d) ? d : weekStart)).ToList(),
                now, weekStart, _currentUser.UserId));
        }

        // La marca va en el mismo guardado que los pagos: o queda todo o nada.
        await MarcarPeriodoAsync(weekStart, weekEnd, earnings.Count, earnings.Sum(e => e.Amount), now, ct, guardar: false);
        if (earnings.Count > 0)
            await _db.CommissionEarnings.AddRangeAsync(earnings, ct);
        await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType        = "BoostBonus",
            RecordsCreated        = earnings.Count,
            TotalAmountCalculated = earnings.Sum(e => e.Amount),
            PeriodDate            = weekStart,
            SkippedReasons        = skipped
        });
    }

    // Caps each enrollment-tree leg at floor(threshold * maxPerBranch) new members and returns the
    // members that count. Gold (threshold=6, cap=0.5) → max 3 per leg. Platinum (12, 0.5) → max 6 per leg.
    private static List<string> CountedMembers(
        List<(string NewMemberId, string LegId)> credits,
        int threshold,
        double maxPerBranch)
    {
        if (threshold == 0) return credits.Select(c => c.NewMemberId).Distinct().ToList();
        var capPerLeg = (int)Math.Floor(threshold * maxPerBranch);
        return credits
            .GroupBy(c => c.LegId)
            .SelectMany(g => g.Select(c => c.NewMemberId).Distinct().Take(capPerLeg))
            .ToList();
    }

    private CommissionEarning MakeEarning(
        string beneficiaryId,
        CommissionType commType,
        decimal amount,
        DateTime now,
        DateTime periodDate)
        => new()
        {
            BeneficiaryMemberId = beneficiaryId,
            CommissionTypeId    = commType.Id,
            Amount              = amount,
            Status              = CommissionEarningStatus.Pending,
            EarnedDate          = now,
            // Del 1 al 15 se paga el 30 (el ultimo dia en febrero); del 16 al 31, el 15 del mes siguiente.
            PaymentDate         = CommissionPaymentDates.Boost(now),
            PeriodDate          = periodDate,
            Notes               = "boost-qualification-50pct",
            CreatedBy           = _currentUser.UserId,
            CreationDate        = now,
            LastUpdateDate      = now
        };

    /// <summary>
    /// Deja la marca de que el periodo ya se calculo, solo si ya termino (un periodo en curso todavia puede
    /// cambiar). Con <paramref name="guardar"/> en false la deja en el contexto para el guardado de los pagos.
    /// </summary>
    private async Task MarcarPeriodoAsync(DateTime inicio, DateTime fin, int registros, decimal total,
        DateTime now, CancellationToken ct, bool guardar = true)
    {
        if (fin > now) return;
        _db.CommissionPeriodRuns.Add(new CommissionPeriodRun
        {
            Bonus          = CommissionPeriodRun.Boost,
            PeriodStart    = inicio,
            RecordsCreated = registros,
            TotalAmount    = total,
            CreatedBy      = _currentUser.UserId ?? "system",
            CreationDate   = now
        });
        if (guardar) await _db.SaveChangesAsync(ct);
    }
}
