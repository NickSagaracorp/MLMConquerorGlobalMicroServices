using Hangfire;
using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — corre los lunes a las 02:00 hora de Nueva York y calcula la semana lunes-domingo que
/// cerro ayer (domingo).
/// </summary>
[Queue("commissions")]
public class BoostBonusJob
{
    private readonly IMediator _mediator;
    private readonly ILogger<BoostBonusJob> _logger;
    private readonly IDateTimeProvider _dateTime;

    public BoostBonusJob(IMediator mediator, ILogger<BoostBonusJob> logger, IDateTimeProvider dateTime)
    {
        _mediator = mediator;
        _logger = logger;
        _dateTime = dateTime;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("BoostBonusJob started at {Time}", _dateTime.Now);

        // La ultima semana completa (lunes a domingo) en hora de Nueva York. Corriendo el lunes, es la que cerro ayer.
        // Antes calculaba la semana en curso el domingo a las 3 AM: las altas del resto del domingo no contaban.
        var hoy = _dateTime.Now.Date;
        var lunesDeEstaSemana = hoy.AddDays(-(((int)hoy.DayOfWeek + 6) % 7));
        var result = await _mediator.Send(new CalculateBoostBonusCommand(lunesDeEstaSemana.AddDays(-7)), ct);
        if (result.IsSuccess)
            _logger.LogInformation("BoostBonus: {Count} records, ${Total:F2}",
                result.Value!.RecordsCreated, result.Value.TotalAmountCalculated);
        else if (ResultadoDelJob.EsError(result))
        {
            // Un error real: el job falla para que Hangfire lo reintente y quede a la vista en el panel.
            _logger.LogError("BoostBonus failed: [{Code}] {Error}", result.ErrorCode, result.Error);
            throw new CalculoFallidoException("BoostBonus", result.ErrorCode, result.Error);
        }

        _logger.LogInformation("BoostBonusJob completed at {Time}", _dateTime.Now);
    }
}
