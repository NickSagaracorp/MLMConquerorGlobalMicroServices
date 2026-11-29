using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;

/// <summary>
/// Calculates Car Bonus for all qualifying ambassadors for a given calendar month.
/// Sin PeriodDate, el mes que acaba de cerrar (NY). Solo meses cerrados: el mes en curso o futuro se rechaza.
/// Lo lanza Hangfire el dia 1 a las 01:30 NY (el mes que cerro) y el barrido diario de las 02:30 NY.
/// </summary>
public record CalculateCarBonusCommand(DateTime? PeriodDate = null)
    : IRequest<Result<CalculationResultResponse>>;
