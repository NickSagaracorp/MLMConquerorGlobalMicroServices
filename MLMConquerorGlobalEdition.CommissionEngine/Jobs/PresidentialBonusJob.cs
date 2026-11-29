using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — corre el dia 1 a las 01:00 hora de Nueva York y calcula el mes que acaba de cerrar.
/// (A las 04:00 UTC del dia 1 en invierno eran las 23:00 del ultimo dia en Nueva York: calculaba el mes equivocado.)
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
        _logger.LogInformation("PresidentialBonusJob started at {Time}", _dateTime.Now);

        // El mes que acaba de terminar. Antes, el dia 1 calculaba el mes que apenas empieza.
        var result = await _mediator.Send(new CalculatePresidentialBonusCommand(_dateTime.Now.AddMonths(-1)), ct);
        if (result.IsSuccess)
            _logger.LogInformation("PresidentialBonus: {Count} records, ${Total:F2}",
                result.Value!.RecordsCreated, result.Value.TotalAmountCalculated);
        else if (ResultadoDelJob.EsError(result, "CALCULATION_IN_PROGRESS"))
        {
            // Un error real: el job falla para que Hangfire lo reintente y quede a la vista en el panel.
            _logger.LogError("PresidentialBonus failed: [{Code}] {Error}", result.ErrorCode, result.Error);
            throw new CalculoFallidoException("PresidentialBonus", result.ErrorCode, result.Error);
        }
        else
            _logger.LogInformation("PresidentialBonus: {Code}", result.ErrorCode);

        _logger.LogInformation("PresidentialBonusJob completed at {Time}", _dateTime.Now);
    }
}
