using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Constants;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;

/// <summary>
/// Rank Achievement Bonus (plan p. 6, 12, 14 y 16).
/// <list type="bullet">
/// <item>Un rango se logra cuando el ambassador lo califica los dias seguidos de su periodo de calificacion
/// (<c>RankRequirement.LifetimeHoldingDuration</c>; 0 = basta un dia). La calificacion es la del motor de
/// rangos, con la misma foto en bloque que el residual.</item>
/// <item>Se paga una vez por rango, <c>RankRequirement.RankBonus</c>, y en orden: no se logra un rango sin
/// haber logrado el anterior.</item>
/// <item>Cuotas: hasta Sapphire un pago un mes despues; Diamond (SortOrder 10 a 14) en 2 cuotas y Royal
/// (15 a 19) en 4, el dia 10 de cada mes.</item>
/// <item>Solo cuenta lo que esta por encima de <see cref="MemberRankAchievementState.HighestAwardedSortOrder"/>,
/// que la migracion sembro con el rango de por vida de cada uno.</item>
/// </list>
/// Idempotente en el mismo dia: la racha no avanza dos veces y lo logrado no se vuelve a pagar.
/// </summary>
public class EvaluateRankAchievementsHandler
    : IRequestHandler<EvaluateRankAchievementsCommand, Result<CalculationResultResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;
    private readonly IRankQualificationService _qualification;

    public EvaluateRankAchievementsHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser, IRankQualificationService qualification)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
        _qualification = qualification;
    }

    public async Task<Result<CalculationResultResponse>> Handle(EvaluateRankAchievementsCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;
        var day = (command.PeriodDate ?? now).Date;
        var userId = _currentUser.UserId;

        var ranks = (await _db.RankDefinitions.AsNoTracking()
                .Where(r => r.Status == RankDefinitionStatus.Active && r.SortOrder > 0)
                .Select(r => new { r.Id, r.Name, r.SortOrder, Req = r.Requirements.OrderBy(q => q.LevelNo).FirstOrDefault() })
                .ToListAsync(ct))
            .Where(r => r.Req is not null)
            .OrderBy(r => r.SortOrder)
            .ToList();
        if (ranks.Count == 0)
            return Result<CalculationResultResponse>.Failure("NO_RANKS", "No active ranks configured.");

        var typeByRank = await _db.CommissionTypes.AsNoTracking()
            .Where(t => t.IsActive && t.CommissionCategoryId == RankAchievementBonus.CategoryId && t.LifeTimeRank > 0)
            .ToDictionaryAsync(t => t.LifeTimeRank, ct);

        // Los mismos ambassadors que evalua el residual: activos con puntos de equipo.
        var memberIds = await (
            from s in _db.MemberStatistics.AsNoTracking()
            join m in _db.MemberProfiles.AsNoTracking() on s.MemberId equals m.MemberId
            where m.MemberType == MemberType.Ambassador
               && m.Status == Domain.Entities.Member.MemberAccountStatus.Active
               && (s.DualTeamPoints > 0 || s.EnrollmentPoints > 0)
            select s.MemberId).ToListAsync(ct);

        var states = await _db.MemberRankAchievementStates.ToDictionaryAsync(s => s.MemberId, StringComparer.Ordinal, ct);
        var streaks = (await _db.MemberRankStreaks.ToListAsync(ct))
            .ToDictionary(s => (s.MemberId, s.RankDefinitionId));
        var topSortOrder = ranks[^1].SortOrder;

        // Solo hace falta la foto de quien todavia tiene rangos por lograr.
        var pending = memberIds
            .Where(id => !states.TryGetValue(id, out var st) || st.HighestAwardedSortOrder < topSortOrder)
            .ToList();
        var inputs = await _qualification.GetQualificationInputsForManyAsync(pending, ct);

        var earnings = new List<CommissionEarning>();
        var awards = 0;
        var skipped = new List<string>();

        foreach (var memberId in pending)
        {
            if (!inputs.TryGetValue(memberId, out var foto)) continue;
            states.TryGetValue(memberId, out var state);
            var highest = state?.HighestAwardedSortOrder ?? 0;
            var open = ranks.Where(r => r.SortOrder > highest).ToList();

            // 1. La racha de cada rango por lograr: sigue si califico ayer, empieza si no.
            foreach (var r in open)
            {
                var key = (memberId, r.Id);
                var qualifies = RankQualificationService.Evaluate(foto, r.Req!).Qualifies;
                streaks.TryGetValue(key, out var streak);
                if (!qualifies)
                {
                    if (streak is not null) { _db.MemberRankStreaks.Remove(streak); streaks.Remove(key); }
                    continue;
                }
                if (streak is null)
                {
                    streak = new MemberRankStreak
                    {
                        MemberId = memberId, RankDefinitionId = r.Id, StreakStart = day, LastQualifiedDate = day,
                        CreatedBy = userId, CreationDate = now,
                    };
                    _db.MemberRankStreaks.Add(streak);
                    streaks[key] = streak;
                }
                else if (streak.LastQualifiedDate == day.AddDays(-1))
                    streak.LastQualifiedDate = day;
                else if (streak.LastQualifiedDate != day)
                {
                    streak.StreakStart = day;
                    streak.LastQualifiedDate = day;
                }
            }

            // 2. Lo que completa su periodo se logra, en orden.
            foreach (var r in open)
            {
                if (!streaks.TryGetValue((memberId, r.Id), out var streak) || streak.LastQualifiedDate != day) break;
                var days = (streak.LastQualifiedDate - streak.StreakStart).Days + 1;
                if (days < Math.Max(1, r.Req!.LifetimeHoldingDuration)) break;

                highest = r.SortOrder;
                awards++;
                _db.MemberRankStreaks.Remove(streak);
                streaks.Remove((memberId, r.Id));

                if (r.Req.RankBonus > 0 && typeByRank.TryGetValue(r.SortOrder, out var type))
                    earnings.AddRange(Installments(memberId, type, r.Name, r.Req.RankBonus, days, r.SortOrder, day, now, userId));
                else
                    skipped.Add($"{memberId}: {r.Name} logrado sin monto o sin tipo de comision.");
            }

            if (highest > (state?.HighestAwardedSortOrder ?? 0))
            {
                if (state is null)
                {
                    state = new MemberRankAchievementState { MemberId = memberId, CreatedBy = userId, CreationDate = now };
                    _db.MemberRankAchievementStates.Add(state);
                    states[memberId] = state;
                }
                state.HighestAwardedSortOrder = highest;
                state.IsBaseline = false;
                state.LastUpdateDate = now;
            }
        }

        // Quien no califico hoy un rango (o no se evaluo: inactivo, sin puntos) pierde su racha.
        foreach (var broken in streaks.Values.Where(s => s.LastQualifiedDate < day).ToList())
            _db.MemberRankStreaks.Remove(broken);

        if (earnings.Count > 0) await _db.CommissionEarnings.AddRangeAsync(earnings, ct);
        await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType = "RankAchievementBonus",
            RecordsCreated = earnings.Count,
            TotalAmountCalculated = earnings.Sum(e => e.Amount),
            PeriodDate = day,
            SkippedReasons = skipped.Prepend($"{awards} rangos logrados por {pending.Count} ambassadors evaluados.").ToList()
        });
    }

    /// <summary>Plan p. 16: hasta Sapphire, un pago al mes; Diamond 2 cuotas y Royal 4, el dia 10 de cada mes.</summary>
    private static IEnumerable<CommissionEarning> Installments(
        string memberId, CommissionType type, string rankName, decimal amount, int days, int sortOrder,
        DateTime day, DateTime now, string userId)
    {
        var count = sortOrder >= RankAchievementBonus.FirstRoyalSortOrder ? 4
                  : sortOrder >= RankAchievementBonus.FirstDiamondSortOrder ? 2
                  : 1;
        var parts = RebillHolds.Split(amount, count);
        for (var i = 0; i < count; i++)
        {
            var month = day.AddMonths(i + 1);
            var payDate = count == 1 ? day.AddMonths(1) : new DateTime(month.Year, month.Month, 10);
            yield return new CommissionEarning
            {
                BeneficiaryMemberId = memberId,
                CommissionTypeId    = type.Id,
                Amount              = parts[i],
                Status              = CommissionEarningStatus.Pending,
                EarnedDate          = now,
                PaymentDate         = payDate,
                PeriodDate          = day,
                Notes               = $"Rank Achievement Bonus {rankName}: {days} dias seguidos calificando"
                                      + (count > 1 ? $" (cuota {i + 1} de {count})" : ""),
                CreatedBy           = userId,
                CreationDate        = now,
                LastUpdateDate      = now
            };
        }
    }
}
