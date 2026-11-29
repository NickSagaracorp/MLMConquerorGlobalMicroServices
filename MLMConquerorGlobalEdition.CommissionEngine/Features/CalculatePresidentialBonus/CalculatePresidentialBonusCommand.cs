using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;

/// <summary>
/// Calculates the Presidential Bonus for ambassadors who hold the required lifetime rank.
/// Lo lanza Hangfire el dia 1 a las 01:00 NY (el mes que cerro). Sin PeriodDate, el mes que acaba de cerrar; solo meses
/// cerrados. Piernas al cierre (foto del ultimo dia del mes) y rango de por vida alcanzado antes del cierre.
/// </summary>
public record CalculatePresidentialBonusCommand(DateTime? PeriodDate = null)
    : IRequest<Result<CalculationResultResponse>>;
