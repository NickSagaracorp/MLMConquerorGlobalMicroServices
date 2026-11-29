using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — corre el dia 1 a las 01:30 hora de Nueva York.
/// Calculates Car Bonus for all qualifying ambassadors in the prior calendar month.
/// </summary>
[Queue("commissions")]
public class CarBonusJob
{
    private readonly IMediator           _mediator;
    private readonly ILogger<CarBonusJob> _logger;
    private readonly IDateTimeProvider _dateTime;

    public CarBonusJob(IMediator mediator, ILogger<CarBonusJob> logger, IDateTimeProvider dateTime)
    {
        _mediator = mediator;
        _logger   = logger;
        _dateTime = dateTime;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("CarBonusJob started at {Time}", _dateTime.Now);

        // Calculate for the month that just ended
        var priorMonth = _dateTime.Now.AddMonths(-1); // hora de Nueva York, como el calculo
        var result = await _mediator.Send(new CalculateCarBonusCommand(priorMonth), ct);

        if (result.IsSuccess)
            _logger.LogInformation(
                "CarBonus {Period}: {Count} record(s), ${Total:F2}",
                priorMonth.ToString("yyyy-MM"),
                result.Value!.RecordsCreated,
                result.Value.TotalAmountCalculated);
        else if (ResultadoDelJob.EsError(result, "CALCULATION_IN_PROGRESS"))
        {
            // Un error real: el job falla para que Hangfire lo reintente y quede a la vista en el panel.
            _logger.LogError(
                "CarBonus {Period} failed: [{Code}] {Error}",
                priorMonth.ToString("yyyy-MM"),
                result.ErrorCode,
                result.Error);
            throw new CalculoFallidoException("CarBonus", result.ErrorCode, result.Error);
        }
        else
            _logger.LogInformation("CarBonus {Period}: {Code}", priorMonth.ToString("yyyy-MM"), result.ErrorCode);

        _logger.LogInformation("CarBonusJob completed at {Time}", _dateTime.Now);
    }
}
