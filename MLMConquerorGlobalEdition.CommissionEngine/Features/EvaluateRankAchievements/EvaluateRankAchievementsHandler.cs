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
using MemberAccountStatus = MLMConquerorGlobalEdition.Domain.Entities.Member.MemberAccountStatus;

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
///
/// <para><b>Dias sin evaluacion del sistema.</b> Cada dia evaluado deja su marca (CommissionPeriodRun
/// <see cref="CommissionPeriodRun.RankAchievement"/>). Si entre el ultimo dia evaluado y el de hoy faltan dias (el job
/// nocturno no corrio o fallo antes de este paso), antes de evaluar hoy se recuperan en orden:</para>
/// <list type="bullet">
/// <item>con la foto diaria de ese dia (DailyPointsSnapshots, la que escribio el residual con los numeros de ese dia), se
/// evalua el dia como si hubiera corrido: califica o corta la racha con datos reales;</item>
/// <item>sin foto, el dia es neutro: la falla es del sistema, asi que no corta la racha, pero tampoco se cuenta como dia
/// calificado (no hay dato): la racha se corre un dia (StreakStart y LastQualifiedDate + 1) y conserva los dias que
/// lleva.</item>
/// </list>
/// Sin marcas (primera corrida), el ultimo dia evaluado es la ultima fecha de racha guardada. Evaluar un dia anterior a
/// uno ya evaluado se rechaza: rehacerlo reiniciaba las rachas.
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

    private sealed record Rango(int Id, string Name, int SortOrder, RankRequirement Req);

    /// <summary>Lo que se arrastra de un dia evaluado al siguiente dentro de una corrida.</summary>
    private sealed class Corrida
    {
        public required List<Rango> Ranks { get; init; }
        public required Dictionary<int, CommissionType> TypeByRank { get; init; }
        public required Dictionary<string, MemberRankAchievementState> States { get; init; }
        public required Dictionary<(string MemberId, int RankDefinitionId), MemberRankStreak> Streaks { get; init; }
        public required DateTime Now { get; init; }
        public required string UserId { get; init; }
        public List<CommissionEarning> Earnings { get; } = new();
        public List<string> Skipped { get; } = new();
        public int Awards { get; set; }
        public int TopSortOrder => Ranks[^1].SortOrder;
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
            .Select(r => new Rango(r.Id, r.Name, r.SortOrder, r.Req!))
            .ToList();
        if (ranks.Count == 0)
            return Result<CalculationResultResponse>.Failure("NO_RANKS", "No active ranks configured.");

        var marcas = _db.CommissionPeriodRuns.Where(r => r.Bonus == CommissionPeriodRun.RankAchievement);
        if (await marcas.AnyAsync(r => r.PeriodStart > day, ct))
            return Result<CalculationResultResponse>.Failure("DAY_ALREADY_SUPERSEDED",
                $"Rank Achievement already evaluated a day after {day:yyyy-MM-dd}; evaluating an earlier day would reset the streaks.");

        var corrida = new Corrida
        {
            Ranks = ranks,
            TypeByRank = await _db.CommissionTypes.AsNoTracking()
                .Where(t => t.IsActive && t.CommissionCategoryId == RankAchievementBonus.CategoryId && t.LifeTimeRank > 0)
                .ToDictionaryAsync(t => t.LifeTimeRank, ct),
            States = await _db.MemberRankAchievementStates.ToDictionaryAsync(s => s.MemberId, StringComparer.Ordinal, ct),
            Streaks = (await _db.MemberRankStreaks.ToListAsync(ct)).ToDictionary(s => (s.MemberId, s.RankDefinitionId)),
            Now = now,
            UserId = userId,
        };

        // ── Dias que el sistema no evaluo entre el ultimo evaluado y hoy ─────────────
        var previo = await marcas.Where(r => r.PeriodStart < day).MaxAsync(r => (DateTime?)r.PeriodStart, ct)
                     ?? corrida.Streaks.Values.Where(s => s.LastQualifiedDate < day).Max(s => (DateTime?)s.LastQualifiedDate);
        var recuperados = 0;
        var neutros = 0;
        if (previo is not null)
        {
            for (var f = previo.Value.Date.AddDays(1); f < day; f = f.AddDays(1))
            {
                var foto = await FotosDelDiaAsync(f, corrida, ct);
                if (foto is null)
                {
                    DiaNeutro(f, corrida);
                    neutros++;
                    continue;
                }
                var antes = (corrida.Earnings.Count, corrida.Earnings.Sum(e => e.Amount));
                EvaluarDia(f, foto.Value.Candidatos, foto.Value.Inputs, corrida);
                Marcar(f, corrida.Earnings.Count - antes.Item1, corrida.Earnings.Sum(e => e.Amount) - antes.Item2, corrida);
                recuperados++;
            }
        }

        // ── El dia, con la foto en vivo (la misma carga en bloque que el residual) ─────
        // Los mismos ambassadors que evalua el residual: activos con puntos de equipo.
        var memberIds = await (
            from s in _db.MemberStatistics.AsNoTracking()
            join m in _db.MemberProfiles.AsNoTracking() on s.MemberId equals m.MemberId
            where m.MemberType == MemberType.Ambassador
               && m.Status == MemberAccountStatus.Active
               && (s.DualTeamPoints > 0 || s.EnrollmentPoints > 0)
            select s.MemberId).ToListAsync(ct);

        // Solo hace falta la foto de quien todavia tiene rangos por lograr.
        var pending = Pendientes(memberIds, corrida);
        var inputs = await _qualification.GetQualificationInputsForManyAsync(pending, ct);
        var antesHoy = (corrida.Earnings.Count, corrida.Earnings.Sum(e => e.Amount));
        EvaluarDia(day, pending, inputs, corrida);
        if (!await marcas.AnyAsync(r => r.PeriodStart == day, ct))
            Marcar(day, corrida.Earnings.Count - antesHoy.Item1, corrida.Earnings.Sum(e => e.Amount) - antesHoy.Item2, corrida);

        if (corrida.Earnings.Count > 0) await _db.CommissionEarnings.AddRangeAsync(corrida.Earnings, ct);
        await _db.SaveChangesAsync(ct);

        var resumen = new List<string> { $"{corrida.Awards} rangos logrados por {pending.Count} ambassadors evaluados." };
        if (recuperados + neutros > 0)
            resumen.Add($"Dias sin evaluar antes de {day:yyyy-MM-dd}: {recuperados} recuperados con la foto diaria, {neutros} neutros (sin foto: ni cortan ni cuentan).");

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType = "RankAchievementBonus",
            RecordsCreated = corrida.Earnings.Count,
            TotalAmountCalculated = corrida.Earnings.Sum(e => e.Amount),
            PeriodDate = day,
            SkippedReasons = resumen.Concat(corrida.Skipped).ToList()
        });
    }

    private static List<string> Pendientes(IEnumerable<string> memberIds, Corrida c) =>
        memberIds
            .Where(id => !c.States.TryGetValue(id, out var st) || st.HighestAwardedSortOrder < c.TopSortOrder)
            .ToList();

    /// <summary>Un dia evaluado: rachas, logros en orden y, al final, se corta la racha de quien no califico ese dia.</summary>
    private void EvaluarDia(DateTime day, IReadOnlyList<string> pending, IReadOnlyDictionary<string, RankQualificationInputs> inputs,
        Corrida c)
    {
        foreach (var memberId in pending)
        {
            if (!inputs.TryGetValue(memberId, out var foto)) continue;
            c.States.TryGetValue(memberId, out var state);
            var highest = state?.HighestAwardedSortOrder ?? 0;
            var open = c.Ranks.Where(r => r.SortOrder > highest).ToList();

            // 1. La racha de cada rango por lograr: sigue si califico el dia anterior, empieza si no.
            foreach (var r in open)
            {
                var key = (memberId, r.Id);
                var qualifies = RankQualificationService.Evaluate(foto, r.Req).Qualifies;
                c.Streaks.TryGetValue(key, out var streak);
                if (!qualifies)
                {
                    if (streak is not null) { _db.MemberRankStreaks.Remove(streak); c.Streaks.Remove(key); }
                    continue;
                }
                if (streak is null)
                {
                    streak = new MemberRankStreak
                    {
                        MemberId = memberId, RankDefinitionId = r.Id, StreakStart = day, LastQualifiedDate = day,
                        CreatedBy = c.UserId, CreationDate = c.Now,
                    };
                    _db.MemberRankStreaks.Add(streak);
                    c.Streaks[key] = streak;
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
                if (!c.Streaks.TryGetValue((memberId, r.Id), out var streak) || streak.LastQualifiedDate != day) break;
                var days = (streak.LastQualifiedDate - streak.StreakStart).Days + 1;
                if (days < Math.Max(1, r.Req.LifetimeHoldingDuration)) break;

                highest = r.SortOrder;
                c.Awards++;
                _db.MemberRankStreaks.Remove(streak);
                c.Streaks.Remove((memberId, r.Id));

                if (r.Req.RankBonus > 0 && c.TypeByRank.TryGetValue(r.SortOrder, out var type))
                    c.Earnings.AddRange(Installments(memberId, type, r.Name, r.Req.RankBonus, days, r.SortOrder, day, c.Now, c.UserId));
                else
                    c.Skipped.Add($"{memberId}: {r.Name} logrado sin monto o sin tipo de comision.");
            }

            if (highest > (state?.HighestAwardedSortOrder ?? 0))
            {
                if (state is null)
                {
                    state = new MemberRankAchievementState { MemberId = memberId, CreatedBy = c.UserId, CreationDate = c.Now };
                    _db.MemberRankAchievementStates.Add(state);
                    c.States[memberId] = state;
                }
                state.HighestAwardedSortOrder = highest;
                state.IsBaseline = false;
                state.LastUpdateDate = c.Now;
            }
        }

        // Quien no califico ese dia un rango (o no se evaluo: inactivo, sin puntos) pierde su racha.
        foreach (var broken in c.Streaks.Where(s => s.Value.LastQualifiedDate < day).ToList())
        {
            _db.MemberRankStreaks.Remove(broken.Value);
            c.Streaks.Remove(broken.Key);
        }
    }

    /// <summary>
    /// Un dia sin evaluacion y sin foto: no corta ni cuenta. Las rachas vivas (calificadas el dia anterior) se corren un
    /// dia, asi siguen siendo de dias seguidos y conservan los dias que llevaban.
    /// </summary>
    private static void DiaNeutro(DateTime day, Corrida c)
    {
        foreach (var s in c.Streaks.Values.Where(s => s.LastQualifiedDate == day.AddDays(-1)))
        {
            s.StreakStart = s.StreakStart.AddDays(1);
            s.LastQualifiedDate = day;
        }
    }

    private void Marcar(DateTime day, int records, decimal total, Corrida c) =>
        _db.CommissionPeriodRuns.Add(new CommissionPeriodRun
        {
            Bonus = CommissionPeriodRun.RankAchievement, PeriodStart = day, RecordsCreated = records, TotalAmount = total,
            CreatedBy = c.UserId, CreationDate = c.Now
        });

    /// <summary>
    /// La foto de calificacion de cada candidato de un dia pasado, desde DailyPointsSnapshots (null si ese dia no tiene
    /// foto). Candidatos: ambassadors activos ese dia con puntos de equipo y rangos por lograr. La foto guarda la puerta,
    /// la PCP, los PersonalPoints, las piernas y el sponsor de inscripcion (las ramas son los renglones con ese sponsor y
    /// sus EnrollmentPoints de ese dia). No guarda externos ni ventas: si algun rango los pide, salen de la carga en vivo
    /// de esos candidatos (hoy todos los rangos los tienen en 0). Lee el dia entero (una vez por dia recuperado).
    /// </summary>
    private async Task<(List<string> Candidatos, Dictionary<string, RankQualificationInputs> Inputs)?> FotosDelDiaAsync(
        DateTime day, Corrida c, CancellationToken ct)
    {
        if (!await _db.DailyPointsSnapshots.AsNoTracking().AnyAsync(s => s.SnapshotDate == day, ct))
            return null;

        var filas = await _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => s.SnapshotDate == day)
            .Select(s => new
            {
                s.MemberId, s.MemberType, s.AccountStatus, s.MeetsGate, s.PersonalCustomerPoints, s.PersonalPoints,
                s.LeftLegPoints, s.RightLegPoints, s.EnrollmentPoints, s.EnrollmentSponsorId, s.DualTeamPoints
            })
            .ToListAsync(ct);

        var candidatos = Pendientes(filas
            .Where(f => f.MemberType == MemberType.Ambassador && f.AccountStatus == MemberAccountStatus.Active
                     && (f.DualTeamPoints > 0 || f.EnrollmentPoints > 0))
            .Select(f => f.MemberId), c);
        var quiero = new HashSet<string>(candidatos, StringComparer.Ordinal);

        var ramas = filas
            .Where(f => f.EnrollmentSponsorId != null && quiero.Contains(f.EnrollmentSponsorId))
            .ToLookup(f => f.EnrollmentSponsorId!, f => new EnrollmentBranchPoints(f.MemberId, f.EnrollmentPoints), StringComparer.Ordinal);

        IReadOnlyDictionary<string, RankQualificationInputs>? vivos = null;
        if (c.Ranks.Any(r => r.Req.ExternalMembers > 0 || r.Req.SalesVolume > 0))
            vivos = await _qualification.GetQualificationInputsForManyAsync(candidatos, ct);

        var inputs = new Dictionary<string, RankQualificationInputs>(candidatos.Count, StringComparer.Ordinal);
        foreach (var f in filas.Where(f => quiero.Contains(f.MemberId)))
        {
            RankQualificationInputs? vivo = null;
            vivos?.TryGetValue(f.MemberId, out vivo);
            inputs[f.MemberId] = new RankQualificationInputs(
                f.MeetsGate, f.PersonalCustomerPoints, vivo?.SponsoredMembersCount ?? 0,
                vivo?.GateMinSponsoredMembers ?? 0, vivo?.GateMinPersonalPointsWithSponsors ?? 0,
                vivo?.GateMinPersonalPointsWithoutSponsors ?? 0,
                f.LeftLegPoints, f.RightLegPoints, ramas[f.MemberId].ToList(), f.PersonalPoints,
                vivo?.ExternalMembersCount ?? 0, vivo?.SalesVolume ?? 0m);
        }
        return (candidatos, inputs);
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
