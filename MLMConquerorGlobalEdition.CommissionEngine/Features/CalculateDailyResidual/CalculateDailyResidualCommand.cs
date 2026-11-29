using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;

/// <summary>
/// Calculates the binary (Dual Team) daily residual for all active ambassadors.
/// Lo lanza Hangfire cada noche a las 00:30 hora de Nueva York con PeriodDate = el dia que acaba de cerrar (ayer NY).
/// Sin PeriodDate (corrida manual) calcula hoy (IDateTimeProvider.Now, hora de Nueva York).
/// </summary>
/// <param name="SoloFoto">
/// Solo escribe la foto diaria de puntos, con el mismo calculo, sin crear pagos (para medir con datos reales sin
/// dinero). No marca el dia como calculado. El job nocturno nunca lo usa.
/// </param>
public record CalculateDailyResidualCommand(DateTime? PeriodDate = null, bool SoloFoto = false)
    : IRequest<Result<CalculationResultResponse>>;
