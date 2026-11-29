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

        if (alreadyRan)
            return Result<CalculationResultResponse>.Failure(
                "ALREADY_CALCULATED",
                $"Daily residual for period {periodDate:yyyy-MM-dd} was already calculated.");

        // Todos los miembros del arbol, activos o no: la foto del dia lleva a todos (una pierna cancelada sigue
        // teniendo puntos debajo). Sin estadistica cuentan con 0.
        var miembros = await (
            from m in _db.MemberProfiles.AsNoTracking()
            join st in _db.MemberStatistics.AsNoTracking() on m.MemberId equals st.MemberId into sts
            from s in sts.DefaultIfEmpty()
            select new
            {
                m.MemberId,
                m.MemberType,
                m.Status,
                DualTeamPoints   = s == null ? 0 : s.DualTeamPoints,
                EnrollmentPoints = s == null ? 0 : s.EnrollmentPoints,
                PersonalPoints   = s == null ? 0 : s.PersonalPoints
            }
        ).ToListAsync(ct);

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

        foreach (var s in miembros)
        {
            inputs.TryGetValue(s.MemberId, out var entrada);
            var fila = new DailyPointsSnapshot
            {
                SnapshotDate           = periodDate,
                MemberId               = s.MemberId,
                MemberType             = s.MemberType,
                AccountStatus          = s.Status,
                MembershipLevelId      = niveles.TryGetValue(s.MemberId, out var nivel) ? nivel : null,
                MeetsGate              = entrada?.MeetsGate ?? false,
                PersonalCustomerPoints = entrada?.PersonalCustomerPoints ?? 0,
                PersonalPoints         = s.PersonalPoints,
                LeftLegPoints          = entrada?.LeftLegPoints ?? 0,
                RightLegPoints         = entrada?.RightLegPoints ?? 0,
                EnrollmentPoints       = s.EnrollmentPoints
            };
            foto.Add(fila);

            // Solo los ambassadors tienen rango.
            if (entrada is null || s.MemberType != MemberType.Ambassador) continue;

            // El rango actual: el mas alto que califica hoy.
            if (RangoActual.Evaluar(entrada, ranks) is not { } current) continue;
            fila.QualifiedRankId              = current.Rango.Id;
            fila.EligibleDualTeamPoints       = current.Resultado.EligibleDualTeamPoints;
            fila.EligibleEnrollmentTeamPoints = current.Resultado.EligibleEnrollmentTeamPoints;

            // El pago, como siempre: solo a los ambassadors activos con puntos de equipo.
            var cobra = s.Status == Domain.Entities.Member.MemberAccountStatus.Active
                        && (s.DualTeamPoints > 0 || s.EnrollmentPoints > 0);
            if (!cobra) continue;
            if (!typeByRank.TryGetValue(current.Rango.SortOrder, out var type)) continue;

            var amount = type.ActiveAmount ?? 0m;
            if (amount <= 0) continue;
            fila.ResidualAmount = amount;

            earnings.Add(new DailyResidualEarning
            {
                BeneficiaryMemberId          = s.MemberId,
                Amount                       = amount,
                EarnedDate                   = now,
                Status                       = CommissionEarningStatus.Pending,
                Notes                        = $"Daily residual — period {periodDate:yyyy-MM-dd}",
                CreatedBy                    = userId,
                CreationDate                 = now,

                // Foto del dia: el rango actual por el que se pago y los puntos que contaron (con topes).
                CurrentRankId                = current.Rango.Id,
                EligibleDualTeamPoints       = current.Resultado.EligibleDualTeamPoints,
                EligibleEnrollmentTeamPoints = current.Resultado.EligibleEnrollmentTeamPoints,
                PersonalPoints               = s.PersonalPoints
            });
        }

        // Primero la foto (repetirla reemplaza el dia) y despues los pagos, que marcan el dia como calculado: si la
        // foto falla, el dia se vuelve a correr entero.
        await new DailyPointsSnapshotWriter(_db).WriteAsync(periodDate, foto, ct);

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
}

