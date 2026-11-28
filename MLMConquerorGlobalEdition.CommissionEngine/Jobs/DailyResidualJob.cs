using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — runs nightly at 2:00 AM UTC.
/// Calculates binary residual for all active ambassadors,
/// then the matching bonus on the same period (apagado salvo Commissions:MatchingBonus:Enabled = true).
/// </summary>
[Queue("commissions")]
public class DailyResidualJob
{
    private readonly IMediator _mediator;
    private readonly ILogger<DailyResidualJob> _logger;

    public DailyResidualJob(IMediator mediator, ILogger<DailyResidualJob> logger)
    {
        _mediator = mediator;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("DailyResidualJob started at {Time}", DateTime.Now);

        var residualResult = await _mediator.Send(new CalculateDailyResidualCommand(), ct);
        if (residualResult.IsSuccess)
            _logger.LogInformation("DailyResidual: {Count} records, ${Total:F2}",
                residualResult.Value!.RecordsCreated, residualResult.Value.TotalAmountCalculated);
        else
            _logger.LogError("DailyResidual failed: {Error}", residualResult.Error);

        // Matching bonus immediately after residual on the same period
        var matchingResult = await _mediator.Send(new CalculateMatchingBonusCommand(), ct);
        if (matchingResult.IsSuccess)
            _logger.LogInformation("MatchingBonus: {Count} records, ${Total:F2}",
                matchingResult.Value!.RecordsCreated, matchingResult.Value.TotalAmountCalculated);
        else
            _logger.LogError("MatchingBonus failed: {Error}", matchingResult.Error);

        // Rank Achievement Bonus: dias seguidos calificando cada rango, con la foto del mismo dia.
        var achievementResult = await _mediator.Send(new EvaluateRankAchievementsCommand(), ct);
        if (achievementResult.IsSuccess)
            _logger.LogInformation("RankAchievement: {Count} records, ${Total:F2}. {Detail}",
                achievementResult.Value!.RecordsCreated, achievementResult.Value.TotalAmountCalculated,
                achievementResult.Value.SkippedReasons.FirstOrDefault());
        else
            _logger.LogError("RankAchievement failed: {Error}", achievementResult.Error);

        _logger.LogInformation("DailyResidualJob completed at {Time}", DateTime.Now);
    }
}
