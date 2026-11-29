using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Commissions.GetCarBonusStats;

/// <summary>El mes de <paramref name="Month"/> (null = el mes en curso), con los datos al cierre de ese mes.</summary>
public record GetCarBonusStatsQuery(DateTime? Month = null) : IRequest<Result<CarBonusStatsDto>>;
