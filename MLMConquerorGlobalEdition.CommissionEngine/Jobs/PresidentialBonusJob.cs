using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — runs monthly on the 1st at 4:00 AM UTC.
/// </summary>
[Queue("commissions")]
public class PresidentialBonusJob
{
    private readonly IMediator _mediator;
    private readonly ILogger<PresidentialBonusJob> _logger;
    private readonly IDateTimeProvider _dateTime;

    public PresidentialBonusJob(IMediator mediator, ILogger<PresidentialBonusJob> logger, IDateTimeProvider dateTime)
    {
        _mediator = mediator;
        _logger = logger;
        _dateTime = dateTime;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("PresidentialBonusJob started at {Time}", DateTime.Now);

        // El mes que acaba de terminar. Antes, el dia 1 calculaba el mes que apenas empieza.
        var result = await _mediator.Send(new CalculatePresidentialBonusCommand(_dateTime.Now.AddMonths(-1)), ct);
        if (result.IsSuccess)
            _logger.LogInformation("PresidentialBonus: {Count} records, ${Total:F2}",
                result.Value!.RecordsCreated, result.Value.TotalAmountCalculated);
        else
            _logger.LogError("PresidentialBonus failed: {Error}", result.Error);

        _logger.LogInformation("PresidentialBonusJob completed at {Time}", DateTime.Now);
    }
}
