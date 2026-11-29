using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;
using MLMConquerorGlobalEdition.CommissionEngine.Services;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — corre cada noche a las 00:30 hora de Nueva York.
/// Calcula el residual binario del DIA QUE ACABA DE CERRAR en Nueva York (ayer), despues el Matching del mismo dia
/// (solo si hay tipos de Matching activos) y el Rank Achievement del mismo dia. El dia se pasa explicito a los tres:
/// a las 00:30 "hoy" ya es el dia nuevo, y calcularlo pagaria un dia que apenas empieza.
/// Un error real de cualquiera de los tres hace fallar el job (Hangfire lo reintenta); el dia ya calculado no.
/// </summary>
[Queue("commissions")]
public class DailyResidualJob : MLMConquerorGlobalEdition.Repository.Jobs.IDailyResidualJob
{
    private readonly IMediator _mediator;
    private readonly ILogger<DailyResidualJob> _logger;
    private readonly IDateTimeProvider _dateTime;

    public DailyResidualJob(IMediator mediator, ILogger<DailyResidualJob> logger, IDateTimeProvider dateTime)
    {
        _mediator = mediator;
        _logger = logger;
        _dateTime = dateTime;
    }

    /// <summary>El dia que calcula una corrida a la hora <paramref name="ahora"/> (NY): el que acaba de cerrar.</summary>
    public static DateTime DiaCerrado(DateTime ahora) => Features.Comun.ReglasDePeriodo.DiaCerrado(ahora);

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var ahora = _dateTime.Now;
        var dia = DiaCerrado(ahora);
        _logger.LogInformation("DailyResidualJob started at {Time} for {Day:yyyy-MM-dd}", ahora, dia);

        var residualResult = await _mediator.Send(new CalculateDailyResidualCommand(dia), ct);
        if (residualResult.IsSuccess)
            _logger.LogInformation("DailyResidual: {Count} records, ${Total:F2}",
                residualResult.Value!.RecordsCreated, residualResult.Value.TotalAmountCalculated);
        else if (!ResultadoDelJob.EsError(residualResult))
            _logger.LogInformation("DailyResidual {Day:yyyy-MM-dd}: {Code}", dia, residualResult.ErrorCode);
        else
        {
            // Sin el residual del dia (ni su foto) el Matching y el Rank Achievement calcularian con datos que faltan:
            // no corren, y el job falla para que Hangfire lo reintente entero (los tres son idempotentes por dia).
            _logger.LogError("DailyResidual failed: [{Code}] {Error}", residualResult.ErrorCode, residualResult.Error);
            throw new CalculoFallidoException("DailyResidual", residualResult.ErrorCode, residualResult.Error);
        }

        var fallas = new List<CalculoFallidoException>();

        // Matching bonus immediately after residual on the same period
        var matchingResult = await _mediator.Send(new CalculateMatchingBonusCommand(dia), ct);
        if (matchingResult.IsSuccess)
            _logger.LogInformation("MatchingBonus: {Count} records, ${Total:F2}",
                matchingResult.Value!.RecordsCreated, matchingResult.Value.TotalAmountCalculated);
        else if (ResultadoDelJob.EsError(matchingResult))
        {
            _logger.LogError("MatchingBonus failed: [{Code}] {Error}", matchingResult.ErrorCode, matchingResult.Error);
            fallas.Add(new CalculoFallidoException("MatchingBonus", matchingResult.ErrorCode, matchingResult.Error));
        }

        // Rank Achievement Bonus: dias seguidos calificando cada rango, con la foto del mismo dia.
        var achievementResult = await _mediator.Send(new EvaluateRankAchievementsCommand(dia), ct);
        if (achievementResult.IsSuccess)
            _logger.LogInformation("RankAchievement: {Count} records, ${Total:F2}. {Detail}",
                achievementResult.Value!.RecordsCreated, achievementResult.Value.TotalAmountCalculated,
                achievementResult.Value.SkippedReasons.FirstOrDefault());
        else if (ResultadoDelJob.EsError(achievementResult))
        {
            _logger.LogError("RankAchievement failed: [{Code}] {Error}", achievementResult.ErrorCode, achievementResult.Error);
            fallas.Add(new CalculoFallidoException("RankAchievement", achievementResult.ErrorCode, achievementResult.Error));
        }

        _logger.LogInformation("DailyResidualJob completed at {Time}", _dateTime.Now);
        if (fallas.Count == 1) throw fallas[0];
        if (fallas.Count > 1) throw new AggregateException("DailyResidualJob: some calculations failed.", fallas);
    }
}
