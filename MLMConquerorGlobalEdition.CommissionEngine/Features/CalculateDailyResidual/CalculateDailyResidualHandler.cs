using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;

// NOTE: As of the RecurringBillingEngine sprint, new daily-residual accruals are written to
// DailyResidualEarning (not CommissionEarning). The weekly DailyResidualConsolidationJob
// aggregates pending DailyResidualEarning rows into a single CommissionEarning credit when
// the member's balance exceeds DailyResidualConsolidationMinimum. Existing CommissionEarning
// rows with the residual type are left untouched (no backfill — handled separately by
// the AddDailyResidualEarningSnapshotFields migration).

public class CalculateDailyResidualHandler
    : IRequestHandler<CalculateDailyResidualCommand, Result<CalculationResultResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;
    private readonly IRankQualificationService _qualification;

    public CalculateDailyResidualHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser, IRankQualificationService qualification)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
        _qualification = qualification;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateDailyResidualCommand command, CancellationToken ct)
    {
        // Las piernas son diferidas; lo que se paga se calcula con la cola vacia. Espera hasta 2 min a un movimiento.
        await LegPointMaintenance.DrainAsync(_db, ct: ct, lockTimeoutMs: 120_000);

        var now = _dateTime.Now;
        var periodDate = (command.PeriodDate ?? now).Date;
        // El pago se fecha DENTRO del dia que paga: el job corre a las 00:30 NY del dia siguiente y fecharlo con la hora
        // de la corrida lo pondria en el dia nuevo (la guarda de doble corrida, el Matching y las pantallas leen el dia
        // por EarnedDate). Para un dia ya cerrado es su ultimo segundo; para hoy, la hora de la corrida.
        var finDelDia  = periodDate.AddDays(1).AddSeconds(-1);
        var earnedDate = now < finDelDia ? now : finDelDia;

        // Load active residual commission types (binary, not paid on signup)
        var residualTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && t.ResidualBased && !t.IsPaidOnSignup)
            .ToListAsync(ct);

        if (residualTypes.Count == 0)
            return Result<CalculationResultResponse>.Failure(
                "NO_RESIDUAL_TYPES", "No active residual commission types configured.");

        // Guard against double-run for the same period
        // Now checks DailyResidualEarning (new table) instead of CommissionEarning.
        var alreadyRan = await _db.DailyResidualEarnings
            .AnyAsync(e => e.EarnedDate.Date == periodDate, ct);

        if (alreadyRan && !command.SoloFoto)
            return Result<CalculationResultResponse>.Failure(
                "ALREADY_CALCULATED",
                $"Daily residual for period {periodDate:yyyy-MM-dd} was already calculated.");

        // Todos los miembros del arbol, activos o no: la foto del dia lleva a todos (una pierna cancelada sigue
        // teniendo puntos debajo). Sin estadistica cuentan con 0.
        // Dos lecturas planas, solo con las columnas de la foto (traer la entidad entera con el join tardaba 12 s con
        // el millon).
        var miembros = await _db.MemberProfiles.AsNoTracking()
            .Select(m => new { m.MemberId, m.MemberType, m.Status })
            .ToListAsync(ct);
        var estadisticas = new Dictionary<string, Estadistica>(StringComparer.Ordinal);
        await foreach (var e in _db.MemberStatistics.AsNoTracking()
                           .Select(s => new Estadistica(s.MemberId, s.PersonalPoints, s.EnrollmentPoints, s.ExternalCustomerPoints,
                               s.DualTeamSize, s.EnrollmentTeamSize, s.EnrollmentQualifiedTeamMembers, s.DualTeamPoints,
                               s.QualifiedSponsoredMembers, s.QualifiedSponsoredExternalCustomers, s.EnrollmentTeamGrowth,
                               s.DualteamGrowth, s.EnrollmentTeamPointsGrowth, s.DualTeamPointsGrowth,
                               s.CurrentWeekIncomeGrowth, s.CurrentMonthIncomeGrowth, s.CurrentYearIncomeGrowth))
                           .AsAsyncEnumerable().WithCancellation(ct))
            estadisticas.TryAdd(e.MemberId, e);

        // Donde estaba cada uno en los dos arboles: su upline del Dual Team con su pierna, y su sponsor.
        var duales = new Dictionary<string, (string Upline, TreeSide Lado)>(StringComparer.Ordinal);
        await foreach (var d in _db.DualTeamTree.AsNoTracking()
                           .Where(d => d.ParentMemberId != null)
                           .Select(d => new { d.MemberId, d.ParentMemberId, d.Side })
                           .AsAsyncEnumerable().WithCancellation(ct))
            duales.TryAdd(d.MemberId, (d.ParentMemberId!, d.Side));
        var sponsors = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (var g in _db.GenealogyTree.AsNoTracking()
                           .Where(g => g.ParentMemberId != null)
                           .Select(g => new { g.MemberId, g.ParentMemberId })
                           .AsAsyncEnumerable().WithCancellation(ct))
            sponsors.TryAdd(g.MemberId, g.ParentMemberId!);

        // Nivel de la membresia activa mas alta de cada miembro.
        var niveles = new Dictionary<string, int>(StringComparer.Ordinal);
        await foreach (var sub in _db.MembershipSubscriptions.AsNoTracking()
                           .Where(x => !x.IsDeleted && x.SubscriptionStatus == MembershipStatus.Active)
                           .Select(x => new { x.MemberId, x.MembershipLevelId })
                           .AsAsyncEnumerable().WithCancellation(ct))
            if (!niveles.TryGetValue(sub.MemberId, out var n) || sub.MembershipLevelId > n)
                niveles[sub.MemberId] = sub.MembershipLevelId;

        // Plan de compensacion, p. 9 y 16: el residual de cada dia se calcula por el RANGO ACTUAL que el
        // ambassador califica ese dia. Antes se comparaban DualTeamPoints / EnrollmentPoints en bruto contra
        // TeamPoints: sin topes por pierna, sin la puerta universal y sin el Enrollment Team que piden los rangos
        // desde Titanium; y la foto guardaba como rango el de por vida. Ahora el rango sale de la misma
        // calificacion que usa el motor de rangos, con las fotos cargadas en bloque.
        var ranks = await RangoActual.RangosAsync(_db, ct);

        // Un tipo de residual por rango (CommissionType.CurrentRank = SortOrder del rango).
        var typeByRank = residualTypes
            .Where(t => t.CurrentRank > 0)
            .GroupBy(t => t.CurrentRank)
            .ToDictionary(g => g.Key, g => g.First());

        var inputs = await _qualification.GetQualificationInputsForManyAsync(miembros.Select(m => m.MemberId).ToList(), ct);
        var userId = _currentUser.UserId;
        var earnings = new List<DailyResidualEarning>();
        var foto = new List<DailyPointsSnapshot>(miembros.Count);

        // El rango que persigue cada ambassador: con el se mide lo que le aportan su pierna y sus ramas.
        var persigue = new Dictionary<string, RangoEvaluable>(StringComparer.Ordinal);

        foreach (var m in miembros)
        {
            var st = estadisticas.GetValueOrDefault(m.MemberId);
            inputs.TryGetValue(m.MemberId, out var entrada);
            var enDual = duales.TryGetValue(m.MemberId, out var dual);
            var fila = new DailyPointsSnapshot
            {
                SnapshotDate           = periodDate,
                MemberId               = m.MemberId,
                MemberType             = m.MemberType,
                AccountStatus          = m.Status,
                MembershipLevelId      = niveles.TryGetValue(m.MemberId, out var nivel) ? nivel : null,
                MeetsGate              = entrada?.MeetsGate ?? false,
                PersonalCustomerPoints = entrada?.PersonalCustomerPoints ?? 0,
                PersonalPoints         = st?.PersonalPoints ?? 0,
                LeftLegPoints          = entrada?.LeftLegPoints ?? 0,
                RightLegPoints         = entrada?.RightLegPoints ?? 0,
                EnrollmentPoints       = st?.EnrollmentPoints ?? 0,

                EnrollmentSponsorId    = sponsors.GetValueOrDefault(m.MemberId),
                DualUplineId           = enDual ? dual.Upline : null,
                DualSide               = enDual ? dual.Lado : null,

                ExternalCustomerPoints              = st?.ExternalCustomerPoints ?? 0,
                DualTeamSize                        = st?.DualTeamSize ?? 0,
                EnrollmentTeamSize                  = st?.EnrollmentTeamSize ?? 0,
                EnrollmentQualifiedTeamMembers      = st?.EnrollmentQualifiedTeamMembers ?? 0,
                DualTeamPoints                      = st?.DualTeamPoints ?? 0,
                QualifiedSponsoredMembers           = st?.QualifiedSponsoredMembers ?? 0,
                QualifiedSponsoredExternalCustomers = st?.QualifiedSponsoredExternalCustomers ?? 0,
                EnrollmentTeamGrowth                = st?.EnrollmentTeamGrowth ?? 0,
                DualTeamGrowth                      = st?.DualteamGrowth ?? 0,
                EnrollmentTeamPointsGrowth          = st?.EnrollmentTeamPointsGrowth ?? 0,
                DualTeamPointsGrowth                = st?.DualTeamPointsGrowth ?? 0,
                CurrentWeekIncomeGrowth             = st?.CurrentWeekIncomeGrowth ?? 0m,
                CurrentMonthIncomeGrowth            = st?.CurrentMonthIncomeGrowth ?? 0m,
                CurrentYearIncomeGrowth             = st?.CurrentYearIncomeGrowth ?? 0m
            };
            foto.Add(fila);

            // Solo los ambassadors tienen rango.
            if (m.MemberType != MemberType.Ambassador) continue;

            // El rango actual: el mas alto que califica hoy; y el que persigue, el siguiente.
            var evaluado = entrada is null ? null : RangoActual.Evaluar(entrada, ranks);
            if (RangoActual.Persigue(evaluado?.Rango, ranks) is { } meta)
            {
                persigue[m.MemberId] = meta;
                fila.PursuedRankId   = meta.Id;
            }
            if (evaluado is not { } current) continue;
            fila.QualifiedRankId              = current.Rango.Id;
            fila.EligibleDualTeamPoints       = current.Resultado.EligibleDualTeamPoints;
            fila.EligibleEnrollmentTeamPoints = current.Resultado.EligibleEnrollmentTeamPoints;

            // El pago, como siempre: solo a los ambassadors activos con puntos de equipo.
            var cobra = m.Status == Domain.Entities.Member.MemberAccountStatus.Active
                        && (fila.DualTeamPoints > 0 || fila.EnrollmentPoints > 0);
            if (!cobra) continue;
            if (!typeByRank.TryGetValue(current.Rango.SortOrder, out var type)) continue;

            var amount = type.ActiveAmount ?? 0m;
            if (amount <= 0) continue;
            fila.ResidualAmount = amount;

            earnings.Add(new DailyResidualEarning
            {
                BeneficiaryMemberId          = m.MemberId,
                Amount                       = amount,
                EarnedDate                   = earnedDate,
                Status                       = CommissionEarningStatus.Pending,
                Notes                        = $"Daily residual — period {periodDate:yyyy-MM-dd}",
                CreatedBy                    = userId,
                CreationDate                 = now,

                // Foto del dia: el rango actual por el que se pago y los puntos que contaron (con topes).
                CurrentRankId                = current.Rango.Id,
                EligibleDualTeamPoints       = current.Resultado.EligibleDualTeamPoints,
                EligibleEnrollmentTeamPoints = current.Resultado.EligibleEnrollmentTeamPoints,
                PersonalPoints               = fila.PersonalPoints
            });
        }

        // Lo que cada uno le da a su upline para el rango que el upline persigue: la pierna del upline de su lado
        // hasta el tope por pierna, y su rama (sus EnrollmentPoints) hasta el tope por rama de su sponsor.
        foreach (var fila in foto)
        {
            if (fila.DualUplineId is { } up && fila.DualSide is { } lado
                && persigue.TryGetValue(up, out var metaUp) && inputs.TryGetValue(up, out var entradaUp))
                fila.DualTeamPointsToUpline = RangoActual.AporteDePierna(
                    metaUp.Requirement, lado == TreeSide.Left ? entradaUp.LeftLegPoints : entradaUp.RightLegPoints);

            if (fila.EnrollmentSponsorId is { } sp && persigue.TryGetValue(sp, out var metaSp))
                fila.EnrollmentPointsToUpline = RangoActual.AporteDeRama(metaSp.Requirement, fila.EnrollmentPoints);
        }

        // Primero la foto (repetirla reemplaza el dia) y despues los pagos, que marcan el dia como calculado: si la
        // foto falla, el dia se vuelve a correr entero.
        await new DailyPointsSnapshotWriter(_db).WriteAsync(periodDate, foto, ct);

        // Solo la foto: ningun pago (lo que habria ganado cada uno queda en la foto, no en DailyResidualEarnings).
        if (command.SoloFoto)
            return Result<CalculationResultResponse>.Success(new CalculationResultResponse
            {
                CommissionType        = "DailyPointsSnapshot",
                RecordsCreated        = foto.Count,
                TotalAmountCalculated = 0m,
                PeriodDate            = periodDate,
                SkippedReasons        = new()
            });

        if (earnings.Count > 0)
        {
            await _db.DailyResidualEarnings.AddRangeAsync(earnings, ct);
            await _db.SaveChangesAsync(ct);
        }

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType = "DailyResidual",
            RecordsCreated = earnings.Count,
            TotalAmountCalculated = earnings.Sum(e => e.Amount),
            PeriodDate = periodDate,
            SkippedReasons = new()
        });
    }

    /// <summary>Las columnas de MemberStatistics que lleva la foto.</summary>
    private sealed record Estadistica(
        string MemberId, int PersonalPoints, int EnrollmentPoints, int ExternalCustomerPoints, int DualTeamSize,
        int EnrollmentTeamSize, int EnrollmentQualifiedTeamMembers, int DualTeamPoints, int QualifiedSponsoredMembers,
        int QualifiedSponsoredExternalCustomers, int EnrollmentTeamGrowth, int DualteamGrowth, int EnrollmentTeamPointsGrowth,
        int DualTeamPointsGrowth, decimal CurrentWeekIncomeGrowth, decimal CurrentMonthIncomeGrowth, decimal CurrentYearIncomeGrowth);
}

