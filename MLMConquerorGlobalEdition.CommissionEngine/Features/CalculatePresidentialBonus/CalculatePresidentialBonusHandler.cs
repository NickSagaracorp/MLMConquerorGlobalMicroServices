using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.Comun;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;

/// <summary>
/// Presidential Bonus: cada mes cerrado paga a quien tenia, al cierre, rango de por vida LifeTimeRank o mas el
/// Percentage % de su pierna debil del Dual Team al cierre.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Rango de por vida al cierre:</b> el mayor <c>SortOrder</c> de <c>MemberRankHistories</c> con
/// <c>AchievedAt</c> antes del dia 1 del mes siguiente (un rango logrado despues no cuenta para ese mes).</item>
/// <item><b>Piernas al cierre:</b> las de la foto diaria (<c>DailyPointsSnapshots</c>) del ultimo dia del mes, que el
/// residual escribe a las 00:30 NY del dia 1, antes de este calculo (01:00 NY). <b>Respaldo</b>, si ese dia no tiene
/// foto (el residual fallo o el mes paso de los 45 dias que se guardan): las piernas de <c>DualTeamTree</c> en el momento
/// de correr, y se avisa en <c>SkippedReasons</c>.</item>
/// <item>Todo con consultas acotadas a los que califican (Jade o mas): ni el arbol ni el historial completos en memoria.</item>
/// <item><b>Fecha de pago:</b> <see cref="ReglasDePeriodo.FechaDePagoMensual"/> (PaymentDelayDays dias despues del ultimo
/// dia del mes; con 15, el dia 15 del mes siguiente).</item>
/// </list>
/// </remarks>
public class CalculatePresidentialBonusHandler
    : IRequestHandler<CalculatePresidentialBonusCommand, Result<CalculationResultResponse>>
{
    /// <summary>CommissionCategories.Id de "Leadership Bonuses" (Boost y Presidential).</summary>
    private const int LeadershipCategoryId = 4;

    private readonly AppDbContext        _db;
    private readonly IDateTimeProvider   _dateTime;
    private readonly ICurrentUserService _currentUser;

    public CalculatePresidentialBonusHandler(
        AppDbContext        db,
        IDateTimeProvider   dateTime,
        ICurrentUserService currentUser)
    {
        _db          = db;
        _dateTime    = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculatePresidentialBonusCommand command, CancellationToken ct)
    {
        var now        = _dateTime.Now;
        // Sin fecha, el mes que acaba de cerrar (NY), igual que el job.
        var monthStart = ReglasDePeriodo.PrimeroDe(command.PeriodDate ?? ReglasDePeriodo.MesCerrado(now));
        var cierre     = monthStart.AddMonths(1);      // corte exclusivo: dia 1 del mes siguiente, 00:00 NY
        var ultimoDia  = cierre.AddDays(-1);

        // Solo meses cerrados: el mes en curso se pagaria con las piernas de hoy y sus pagos lo bloquearian al cerrarse.
        if (ReglasDePeriodo.ValidarMesCerrado(monthStart, now) is { } fueraDePeriodo)
            return fueraDePeriodo;

        // El Presidential es el bono de liderazgo por porcentaje (20 % de la segunda pierna). Antes se
        // elegia por "LifeTimeRank > 0 y no se paga en el alta", y eso tambien recogia el Boost y la
        // antiguedad de rango: salian con importe 0 por tener porcentaje 0, pero entraban en el calculo
        // y en la comprobacion de "ya calculado".
        var presidentialTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && t.CommissionCategoryId == LeadershipCategoryId
                     && t.Percentage > 0 && t.LifeTimeRank > 0 && !t.IsPaidOnSignup)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        if (presidentialTypes.Count == 0)
            return Result<CalculationResultResponse>.Failure(
                "NO_PRESIDENTIAL_TYPES",
                "No active Presidential Bonus commission types configured.");

        // Una corrida a la vez (job y endpoint).
        await using var candado = await CandadoDeCalculo.TomarAsync(_db, CommissionPeriodRun.Presidential, ct);
        if (candado is null)
            return Result<CalculationResultResponse>.Failure(ReglasDePeriodo.CalculoEnCurso,
                "Another Presidential Bonus calculation is running; try again when it finishes.");

        var typeIds = presidentialTypes.Select(t => t.Id).ToList();
        var alreadyRan = await _db.CommissionEarnings.AsNoTracking()
            .AnyAsync(e => typeIds.Contains(e.CommissionTypeId)
                        && e.PeriodDate >= monthStart && e.PeriodDate < cierre, ct);

        // Tambien cuenta como calculado un mes que ya corrio sin pagar a nadie (CommissionPeriodRun).
        alreadyRan = alreadyRan || await _db.CommissionPeriodRuns.AsNoTracking()
            .AnyAsync(r => r.Bonus == CommissionPeriodRun.Presidential && r.PeriodStart == monthStart, ct);

        if (alreadyRan)
            return Result<CalculationResultResponse>.Failure(
                ReglasDePeriodo.YaCalculado,
                $"Presidential Bonus for {monthStart:yyyy-MM} was already calculated.");

        // ── Rango de por vida AL CIERRE: solo lo logrado antes del dia 1 siguiente, agrupado en la base y solo los que
        //    llegan al rango minimo de algun tipo (Jade o mas). Antes se cargaba el historial entero en memoria.
        var rangoMinimo = presidentialTypes.Min(t => t.LifeTimeRank);
        var rangoDePorVida = await (
                from h in _db.MemberRankHistories.AsNoTracking()
                where !h.IsDeleted && h.AchievedAt < cierre
                join r in _db.RankDefinitions.AsNoTracking() on h.RankDefinitionId equals r.Id
                group r.SortOrder by h.MemberId into g
                select new { MemberId = g.Key, Rango = g.Max() })
            .Where(x => x.Rango >= rangoMinimo)
            .ToDictionaryAsync(x => x.MemberId, x => x.Rango, StringComparer.Ordinal, ct);

        var skipped  = new List<string>();
        var earnings = new List<CommissionEarning>();

        // ── Piernas AL CIERRE: la foto del ultimo dia del mes, o el arbol de ahora si ese dia no tiene foto.
        var piernas = new Dictionary<string, (decimal Left, decimal Right)>(StringComparer.Ordinal);
        var origen = "snapshot";
        if (rangoDePorVida.Count > 0)
        {
            // Las piernas son diferidas; si hay que leer el arbol, con la cola vacia. Espera hasta 2 min a un movimiento.
            var hayFoto = await _db.DailyPointsSnapshots.AsNoTracking().AnyAsync(s => s.SnapshotDate == ultimoDia, ct);
            if (hayFoto)
            {
                var calificados = CalificadosAlCierre(cierre, rangoMinimo);
                await foreach (var s in (from s in _db.DailyPointsSnapshots.AsNoTracking()
                                         where s.SnapshotDate == ultimoDia
                                         join c in calificados on s.MemberId equals c
                                         select new { s.MemberId, s.LeftLegPoints, s.RightLegPoints })
                                   .AsAsyncEnumerable().WithCancellation(ct))
                    piernas.TryAdd(s.MemberId, (s.LeftLegPoints, s.RightLegPoints));
            }
            else
            {
                origen = "live";
                await LegPointMaintenance.DrainAsync(_db, ct: ct, lockTimeoutMs: 120_000);
                var calificados = CalificadosAlCierre(cierre, rangoMinimo);
                await foreach (var d in (from d in _db.DualTeamTree.AsNoTracking()
                                         join c in calificados on d.MemberId equals c
                                         select new { d.MemberId, d.LeftLegPoints, d.RightLegPoints })
                                   .AsAsyncEnumerable().WithCancellation(ct))
                    piernas.TryAdd(d.MemberId, (d.LeftLegPoints, d.RightLegPoints)); // un nodo por miembro (el primero)
                skipped.Add($"No daily points snapshot for {ultimoDia:yyyy-MM-dd}: legs read live from DualTeamTree at {now:yyyy-MM-dd HH:mm} (New York).");
            }
        }

        foreach (var commType in presidentialTypes)
        {
            var qualifiedMembers = rangoDePorVida
                .Where(kvp => kvp.Value >= commType.LifeTimeRank)
                .Select(kvp => kvp.Key)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            if (qualifiedMembers.Count == 0)
            {
                skipped.Add($"{commType.Name}: no members meet LifeTimeRank {commType.LifeTimeRank}.");
                continue;
            }

            var paymentDate = ReglasDePeriodo.FechaDePagoMensual(monthStart, commType.PaymentDelayDays);

            foreach (var memberId in qualifiedMembers)
            {
                if (!piernas.TryGetValue(memberId, out var node))
                {
                    skipped.Add($"{commType.Name} — {memberId}: not placed in binary tree at the close of {monthStart:yyyy-MM}.");
                    continue;
                }

                var weakLeg = Math.Min(node.Left, node.Right);

                if (weakLeg <= 0)
                {
                    skipped.Add($"{commType.Name} — {memberId}: weak leg = 0 (L={node.Left}, R={node.Right}).");
                    continue;
                }

                // Commission = weak leg points × percentage rate
                var amount = Math.Round(weakLeg * commType.Percentage / 100m, 2);

                if (amount <= 0)
                {
                    skipped.Add($"{commType.Name} — {memberId}: calculated amount is zero.");
                    continue;
                }

                earnings.Add(new CommissionEarning
                {
                    BeneficiaryMemberId = memberId,
                    CommissionTypeId    = commType.Id,
                    Amount              = amount,
                    Status              = CommissionEarningStatus.Pending,
                    EarnedDate          = now,
                    PaymentDate         = paymentDate,
                    PeriodDate          = monthStart,
                    Notes               = $"Presidential Bonus — weak leg: {weakLeg} pts (L={node.Left}, R={node.Right}, {origen} {ultimoDia:yyyy-MM-dd}), rate: {commType.Percentage}%",
                    CreatedBy           = _currentUser.UserId,
                    CreationDate        = now,
                    LastUpdateDate      = now
                });
            }
        }

        // La marca va en el mismo guardado que los pagos (el mes ya cerro: siempre se marca).
        _db.CommissionPeriodRuns.Add(new CommissionPeriodRun
        {
            Bonus          = CommissionPeriodRun.Presidential,
            PeriodStart    = monthStart,
            RecordsCreated = earnings.Count,
            TotalAmount    = earnings.Sum(e => e.Amount),
            CreatedBy      = _currentUser.UserId ?? "system",
            CreationDate   = now
        });
        if (earnings.Count > 0)
            await _db.CommissionEarnings.AddRangeAsync(earnings, ct);
        await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType        = "PresidentialBonus",
            RecordsCreated        = earnings.Count,
            TotalAmountCalculated = earnings.Sum(e => e.Amount),
            PeriodDate            = monthStart,
            SkippedReasons        = skipped
        });
    }

    /// <summary>Los miembros con rango de por vida &gt;= <paramref name="rangoMinimo"/> antes de <paramref name="cierre"/>, como subconsulta.</summary>
    private IQueryable<string> CalificadosAlCierre(DateTime cierre, int rangoMinimo) =>
        from h in _db.MemberRankHistories.AsNoTracking()
        where !h.IsDeleted && h.AchievedAt < cierre
        join r in _db.RankDefinitions.AsNoTracking() on h.RankDefinitionId equals r.Id
        group r.SortOrder by h.MemberId into g
        where g.Max() >= rangoMinimo
        select g.Key;
}
