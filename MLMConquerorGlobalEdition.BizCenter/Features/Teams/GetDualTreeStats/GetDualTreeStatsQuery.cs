using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetDualTreeStats;

/// <param name="Day">Un dia pasado: las piernas de la foto diaria de ese dia. Null: las de ahora.</param>
public record GetDualTreeStatsQuery(string NodeMemberId, DateTime? Day = null)
    : IRequest<Result<DualTreeStatsDto>>;
