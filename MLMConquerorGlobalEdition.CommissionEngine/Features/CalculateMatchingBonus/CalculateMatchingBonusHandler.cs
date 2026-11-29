using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.Comun;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;

/// <summary>
/// Matching Bonus: al patrocinador directo le paga un porcentaje de lo que ganaron sus inscritos en el
/// periodo sobre la comision base (<see cref="CommissionType.ResidualOverCommissionType"/>).
/// Se enciende y se apaga como las demas: con <c>IsActive</c> del tipo de comision (base de datos / admin).
/// Sin tipos activos termina sin hacer nada, y no es un error.
/// Si la comision base es un residual diario (un tipo DTR), lo lee de <c>DailyResidualEarnings</c> (donde escribe el
/// residual hoy), solo lo pagado por el rango de ese tipo (<c>CurrentRankId</c> con el <c>SortOrder</c> de su
/// <c>CurrentRank</c>); cualquier otra base, de <c>CommissionEarnings</c> por PeriodDate.
/// Solo dias cerrados; una corrida a la vez (candado) y una vez por dia (marca en CommissionPeriodRuns).
/// </summary>
public class CalculateMatchingBonusHandler
    : IRequestHandler<CalculateMatchingBonusCommand, Result<CalculationResultResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;

    public CalculateMatchingBonusHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateMatchingBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;
        // Sin fecha, el dia que acaba de cerrar (ayer NY), el mismo que calcula el residual nocturno.
        var periodDate = (command.PeriodDate ?? ReglasDePeriodo.DiaCerrado(now)).Date;
        var dayEnd = periodDate.AddDays(1);

        // Solo dias cerrados: un dia futuro o el de hoy todavia no tiene todo lo ganado.
        if (ReglasDePeriodo.ValidarDiaCerrado(periodDate, now) is { } fueraDePeriodo)
            return fueraDePeriodo;

        // Matching bonus types: ResidualBased + ResidualOverCommissionType > 0
        var matchingTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && t.ResidualBased && t.ResidualOverCommissionType > 0)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        // Apagado: ningun tipo de Matching activo en la base. No hay nada que pagar y no es un error.
        if (matchingTypes.Count == 0)
            return Result<CalculationResultResponse>.Success(new CalculationResultResponse
            {
                CommissionType = "MatchingBonus",
                PeriodDate = periodDate,
                SkippedReasons = ["Matching Bonus apagado: no hay tipos de comision de Matching activos."]
            });

        // Una corrida a la vez (job y endpoint): sin el candado las dos podian pagar el mismo dia.
        await using var candado = await CandadoDeCalculo.TomarAsync(_db, CommissionPeriodRun.Matching, ct);
        if (candado is null)
            return Result<CalculationResultResponse>.Failure(ReglasDePeriodo.CalculoEnCurso,
                "Another Matching Bonus calculation is running; try again when it finishes.");

        // Ya calculado: la marca del dia (tambien un dia sin pagos) o algun pago de Matching de ese dia.
        var matchingIds = matchingTypes.Select(t => t.Id).ToList();
        var alreadyRan = await _db.CommissionPeriodRuns.AsNoTracking()
                             .AnyAsync(r => r.Bonus == CommissionPeriodRun.Matching && r.PeriodStart == periodDate, ct)
                         || await _db.CommissionEarnings.AsNoTracking()
                             .AnyAsync(e => matchingIds.Contains(e.CommissionTypeId)
                                         && e.PeriodDate >= periodDate && e.PeriodDate < dayEnd, ct);

        if (alreadyRan)
            return Result<CalculationResultResponse>.Failure(
                ReglasDePeriodo.YaCalculado,
                $"Matching Bonus for period {periodDate:yyyy-MM-dd} was already calculated.");

        // Las bases que son residual diario (el residual ya no escribe en CommissionEarnings): los tipos DTR. Cada DTR
        // paga un rango (CurrentRank = SortOrder), y DailyResidualEarnings guarda el rango por el que se pago
        // (CurrentRankId): asi la base suma solo lo de ese tipo, no todo el residual del dia.
        var baseIds = matchingTypes.Select(t => t.ResidualOverCommissionType).Distinct().ToList();
        var dailyResidualBases = await TiposDelResidual.Dtr(_db.CommissionTypes.AsNoTracking())
            .Where(t => baseIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.CurrentRank, ct);

        // Sobre el residual diario solo se calcula un dia que el residual ya calculo: si no, se pagaria sobre cero y el
        // dia quedaria marcado.
        if (matchingTypes.Any(t => dailyResidualBases.ContainsKey(t.ResidualOverCommissionType))
            && !await ResidualCalculadoAsync(periodDate, dayEnd, ct))
            return Result<CalculationResultResponse>.Failure("RESIDUAL_NOT_CALCULATED",
                $"The daily residual for {periodDate:yyyy-MM-dd} has not been calculated yet; the Matching Bonus over it waits for it.");

        var skipped = new List<string>();
        var earnings = new List<CommissionEarning>();

        foreach (var matchType in matchingTypes)
        {
            // Total por patrocinador directo, agrupado en la base: una consulta, sin IN de miembros.
            IQueryable<SponsorTotal> porPatrocinador;
            if (dailyResidualBases.TryGetValue(matchType.ResidualOverCommissionType, out var rangoDeLaBase))
            {
                var residual = _db.DailyResidualEarnings.AsNoTracking()
                    .Where(e => e.EarnedDate >= periodDate && e.EarnedDate < dayEnd
                             && e.Status != CommissionEarningStatus.Cancelled);
                // Un DTR de un rango: solo lo pagado por ese rango. Un tipo residual sin rango (CurrentRank 0): todo.
                if (rangoDeLaBase > 0)
                {
                    var rangos = _db.RankDefinitions.AsNoTracking()
                        .Where(r => r.SortOrder == rangoDeLaBase)
                        .Select(r => (int?)r.Id);
                    residual = residual.Where(e => rangos.Contains(e.CurrentRankId));
                }
                porPatrocinador =
                    from e in residual
                    join m in _db.MemberProfiles.AsNoTracking() on e.BeneficiaryMemberId equals m.MemberId
                    where m.SponsorMemberId != null
                    group e.Amount by m.SponsorMemberId into g
                    select new SponsorTotal { SponsorId = g.Key!, Total = g.Sum() };
            }
            else
            {
                porPatrocinador =
                    from e in _db.CommissionEarnings.AsNoTracking()
                    where e.CommissionTypeId == matchType.ResidualOverCommissionType
                       && e.PeriodDate >= periodDate && e.PeriodDate < dayEnd
                       && e.Status != CommissionEarningStatus.Cancelled
                    join m in _db.MemberProfiles.AsNoTracking() on e.BeneficiaryMemberId equals m.MemberId
                    where m.SponsorMemberId != null
                    group e.Amount by m.SponsorMemberId into g
                    select new SponsorTotal { SponsorId = g.Key!, Total = g.Sum() };
            }

            var sponsorTotals = await porPatrocinador.ToListAsync(ct);
            if (sponsorTotals.Count == 0)
            {
                skipped.Add($"{matchType.Name}: no base commissions found for type {matchType.ResidualOverCommissionType} on {periodDate:yyyy-MM-dd}.");
                continue;
            }

            foreach (var (sponsorId, baseAmount) in sponsorTotals.Select(s => (s.SponsorId, s.Total)))
            {
                var matchAmount = Math.Round(baseAmount * (decimal)matchType.ResidualPercentage / 100, 2);
                if (matchAmount <= 0) continue;

                earnings.Add(new CommissionEarning
                {
                    BeneficiaryMemberId = sponsorId,
                    CommissionTypeId = matchType.Id,
                    Amount = matchAmount,
                    Status = CommissionEarningStatus.Pending,
                    EarnedDate = now,
                    PaymentDate = now.AddDays(matchType.PaymentDelayDays),
                    PeriodDate = periodDate,
                    Notes = $"Matching {matchType.ResidualPercentage}% on ${baseAmount:F2} downline earnings",
                    CreatedBy = _currentUser.UserId,
                    CreationDate = now,
                    LastUpdateDate = now
                });
            }
        }

        // Pagos y marca del dia en un solo guardado: o queda todo o nada. La marca se escribe aunque nadie cobre.
        var total = earnings.Sum(e => e.Amount);
        _db.CommissionPeriodRuns.Add(new CommissionPeriodRun
        {
            Bonus          = CommissionPeriodRun.Matching,
            PeriodStart    = periodDate,
            RecordsCreated = earnings.Count,
            TotalAmount    = total,
            CreatedBy      = _currentUser.UserId ?? "system",
            CreationDate   = now
        });
        if (earnings.Count > 0)
            await _db.CommissionEarnings.AddRangeAsync(earnings, ct);
        await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType = "MatchingBonus",
            RecordsCreated = earnings.Count,
            TotalAmountCalculated = total,
            PeriodDate = periodDate,
            SkippedReasons = skipped
        });
    }

    /// <summary>El residual de ese dia ya corrio: su marca o, antes de la marca, algun pago fechado ese dia.</summary>
    private async Task<bool> ResidualCalculadoAsync(DateTime dia, DateTime fin, CancellationToken ct) =>
        await _db.CommissionPeriodRuns.AsNoTracking()
            .AnyAsync(r => r.Bonus == CommissionPeriodRun.DailyResidual && r.PeriodStart == dia, ct)
        || await _db.DailyResidualEarnings.AsNoTracking().AnyAsync(e => e.EarnedDate >= dia && e.EarnedDate < fin, ct);

    private sealed class SponsorTotal
    {
        public string SponsorId { get; set; } = string.Empty;
        public decimal Total { get; set; }
    }
}
