using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;

/// <summary>
/// Calculates the binary (Dual Team) daily residual for all active ambassadors.
/// Lo lanza Hangfire cada noche a las 00:30 hora de Nueva York con PeriodDate = el dia que acaba de cerrar (ayer NY).
/// Sin PeriodDate (corrida manual) calcula el mismo dia que el job: el que acaba de cerrar (ayer NY).
/// Solo se puede calcular ese dia (ver <see cref="Comun.ReglasDePeriodo"/>): futuro, hoy o anterior a ayer se rechazan.
/// Una corrida a la vez (candado) y una sola vez por dia (marca en CommissionPeriodRuns, tambien sin pagos).
/// </summary>
/// <param name="SoloFoto">
/// Solo escribe la foto diaria de puntos, con el mismo calculo, sin crear pagos (para medir con datos reales sin
/// dinero). No marca el dia como calculado y no reescribe la foto de un dia ya calculado. El job nocturno nunca lo usa.
/// </param>
public record CalculateDailyResidualCommand(DateTime? PeriodDate = null, bool SoloFoto = false)
    : IRequest<Result<CalculationResultResponse>>;
