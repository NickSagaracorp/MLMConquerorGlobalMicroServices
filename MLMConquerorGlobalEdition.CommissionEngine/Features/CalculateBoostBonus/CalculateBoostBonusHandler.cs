using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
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

        // La semana va de lunes a lunes (hora de Nueva York). Cualquier fecha pedida se lleva al lunes de su semana:
        // asi la marca de "semana calculada" (PeriodDate y CommissionPeriodRuns por lunes) la reconoce y no se pagan
        // dos veces las mismas altas con otra ventana de 7 dias. Sin fecha, la ultima semana cerrada.
        var weekStart = command.PeriodDate.HasValue
            ? LunesDe(command.PeriodDate.Value)
            : LunesDe(now).AddDays(-7);
        var weekEnd = weekStart.AddDays(7);

        // Una semana que no ha cerrado todavia puede cambiar: no se calcula.
        if (weekEnd > now)
            return Result<CalculationResultResponse>.Failure(
                "WEEK_NOT_CLOSED",
                $"Boost Bonus week starting {weekStart:yyyy-MM-dd} has not closed yet (closes {weekEnd:yyyy-MM-dd HH:mm}).");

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

        // ── Step 2: Camino del nodo VIGENTE de cada alta (la misma fuente que la pantalla del Boost) ──
        // Antes un ToDictionary por MemberId sobre todas las filas: con dos nodos vivos fallaba la semana entera.
        var newMemberPaths = await CaminosVigentes.DeAsync(_db, eligibleNewMemberIds, ct);

        // ── Step 3: Lifetime rank SortOrder per ambassador ─────────────────────
        // Comp plan: eligibility uses lifetime rank (highest ever achieved), not current rank.
        // El de esa semana: solo los rangos alcanzados antes del lunes siguiente (un rango de despues no
        // califica una semana que ya paso).
        var ambassadorLifetimeRanks = await _db.MemberRankHistories
            .AsNoTracking()
            .Where(h => h.AchievedAt < weekEnd)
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

        var rangosDeNivel = boostTypes.Select(t => t.LifeTimeRank).ToList();
        foreach (var newMemberId in eligibleNewMemberIds)
        {
            if (!newMemberPaths.TryGetValue(newMemberId, out var path) || string.IsNullOrEmpty(path))
            {
                skipped.Add($"{newMemberId}: no enrollment tree path found.");
                continue;
            }

            // segments = ["ROOT", "A", "B", ..., "newMemberId"]; la regla vive en BoostCreditos (la usa tambien
            // la pantalla del Boost).
            var segments = CaminosVigentes.Segmentos(path);
            var creditos = BoostCreditos.DeUnAlta(segments, rangosDeNivel,
                id => ambassadorLifetimeRanks.TryGetValue(id, out var r) ? r : null);

            foreach (var (nivel, upline, pierna) in creditos)
            {
                var map = tierCreditMaps[boostTypes[nivel].Id];
                if (!map.TryGetValue(upline, out var list)) map[upline] = list = [];
                list.Add((NewMemberId: newMemberId, LegId: pierna));
            }

            if (creditos.Count == 0)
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
                var counted = BoostCreditos.Contados(credits.Select(c => (c.NewMemberId, c.LegId)), commType.NewMembers, commType.MaxEnrollmentTeamPointsPerBranch);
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

            earnings.Add(MakeEarning(uplineId, commType, half, now, weekStart, weekEnd));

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

    private CommissionEarning MakeEarning(
        string beneficiaryId,
        CommissionType commType,
        decimal amount,
        DateTime now,
        DateTime periodDate,
        DateTime cierreDeLaSemana)
        => new()
        {
            BeneficiaryMemberId = beneficiaryId,
            CommissionTypeId    = commType.Id,
            Amount              = amount,
            Status              = CommissionEarningStatus.Pending,
            EarnedDate          = now,
            // Del 1 al 15 se paga el 30 (el ultimo dia en febrero); del 16 al 31, el 15 del mes siguiente. Contado
            // desde el cierre de la semana calculada (el lunes siguiente), no desde la corrida: una semana calculada
            // tarde por el barrido se paga cuando le tocaba.
            PaymentDate         = CommissionPaymentDates.Boost(cierreDeLaSemana),
            PeriodDate          = periodDate,
            Notes               = "boost-qualification-50pct",
            CreatedBy           = _currentUser.UserId,
            CreationDate        = now,
            LastUpdateDate      = now
        };

    private static DateTime LunesDe(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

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
