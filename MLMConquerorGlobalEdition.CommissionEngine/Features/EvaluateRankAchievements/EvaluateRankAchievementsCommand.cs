using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;

/// <summary>
/// Cierre del dia del Rank Achievement Bonus: cuenta los dias seguidos que cada ambassador califica cada
/// rango que aun no logro y paga el bono del rango cuando completa su periodo de calificacion.
/// Corre cada noche despues del residual. PeriodDate = hoy si no se indica.
/// </summary>
public record EvaluateRankAchievementsCommand(DateTime? PeriodDate = null)
    : IRequest<Result<CalculationResultResponse>>;
