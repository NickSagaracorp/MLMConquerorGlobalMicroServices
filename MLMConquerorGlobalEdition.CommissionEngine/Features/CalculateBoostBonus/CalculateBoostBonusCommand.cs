using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;

/// <summary>
/// Calculates the Gold/Platinum Boost Bonus for all qualifying ambassadors.
/// Lo dispara BoostBonusJob los lunes a las 02:00 (hora de Nueva York) con la semana que cerro el domingo.
/// PeriodDate se lleva al lunes de su semana; sin ella, la ultima semana cerrada. Una semana que no ha cerrado se
/// rechaza (WEEK_NOT_CLOSED).
/// </summary>
public record CalculateBoostBonusCommand(DateTime? PeriodDate = null)
    : IRequest<Result<CalculationResultResponse>>;
