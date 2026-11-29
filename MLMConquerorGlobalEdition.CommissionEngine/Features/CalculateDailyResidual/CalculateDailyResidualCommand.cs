using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;

/// <summary>
/// Calculates the binary (Dual Team) daily residual for all active ambassadors.
/// Triggered nightly at 2:00 AM UTC by HangFire.
/// PeriodDate defaults to today if not provided.
/// </summary>
/// <param name="SoloFoto">
/// Solo escribe la foto diaria de puntos, con el mismo calculo, sin crear pagos (para medir con datos reales sin
/// dinero). No marca el dia como calculado. El job nocturno nunca lo usa.
/// </param>
public record CalculateDailyResidualCommand(DateTime? PeriodDate = null, bool SoloFoto = false)
    : IRequest<Result<CalculationResultResponse>>;
