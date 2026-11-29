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
    public static DateTime DiaCerrado(DateTime ahora) => ahora.Date.AddDays(-1);

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var ahora = _dateTime.Now;
        var dia = DiaCerrado(ahora);
        _logger.LogInformation("DailyResidualJob started at {Time} for {Day:yyyy-MM-dd}", ahora, dia);

        var residualResult = await _mediator.Send(new CalculateDailyResidualCommand(dia), ct);
        if (residualResult.IsSuccess)
            _logger.LogInformation("DailyResidual: {Count} records, ${Total:F2}",
                residualResult.Value!.RecordsCreated, residualResult.Value.TotalAmountCalculated);
        else
            _logger.LogError("DailyResidual failed: {Error}", residualResult.Error);

        // Matching bonus immediately after residual on the same period
        var matchingResult = await _mediator.Send(new CalculateMatchingBonusCommand(dia), ct);
        if (matchingResult.IsSuccess)
            _logger.LogInformation("MatchingBonus: {Count} records, ${Total:F2}",
                matchingResult.Value!.RecordsCreated, matchingResult.Value.TotalAmountCalculated);
        else
            _logger.LogError("MatchingBonus failed: {Error}", matchingResult.Error);

        // Rank Achievement Bonus: dias seguidos calificando cada rango, con la foto del mismo dia.
        var achievementResult = await _mediator.Send(new EvaluateRankAchievementsCommand(dia), ct);
        if (achievementResult.IsSuccess)
            _logger.LogInformation("RankAchievement: {Count} records, ${Total:F2}. {Detail}",
                achievementResult.Value!.RecordsCreated, achievementResult.Value.TotalAmountCalculated,
                achievementResult.Value.SkippedReasons.FirstOrDefault());
        else
            _logger.LogError("RankAchievement failed: {Error}", achievementResult.Error);

        _logger.LogInformation("DailyResidualJob completed at {Time}", _dateTime.Now);
    }
}
