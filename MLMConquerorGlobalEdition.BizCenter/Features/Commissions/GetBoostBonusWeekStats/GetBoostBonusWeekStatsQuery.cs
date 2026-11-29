using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Commissions.GetBoostBonusWeekStats;

/// <summary>La semana que empieza el lunes de <paramref name="Week"/> (null = la semana en curso).</summary>
public record GetBoostBonusWeekStatsQuery(DateTime? Week = null) : IRequest<Result<BoostBonusWeekStatsDto>>;
