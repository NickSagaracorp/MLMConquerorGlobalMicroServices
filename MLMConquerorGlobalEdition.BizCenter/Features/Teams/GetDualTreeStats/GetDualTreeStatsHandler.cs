using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Teams;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetDualTreeStats;

/// <summary>
/// Left / Right leg point totals for a member's binary-tree position. Thin wrapper over the
/// shared <see cref="IDualTeamService.GetDualTreeStatsAsync"/> — the SAME method the Admin
/// dual-tree/stats endpoint uses, so the two surfaces can never drift. The leg totals come from
/// the denormalised <c>DualTeamTree.LeftLegPoints/RightLegPoints</c> columns (maintained by the
/// placement engine, shared with rank qualification) — O(1), not an O(downline) subtree
/// recompute. Cached for 2 minutes because the visualizer and residuals page hit it per render.
/// </summary>
public class GetDualTreeStatsHandler : IRequestHandler<GetDualTreeStatsQuery, Result<DualTreeStatsDto>>
{
    private readonly IDualTeamService           _dualTeam;
    private readonly ICacheService              _cache;
    private readonly IDailyPointsHistoryService _foto;

    public GetDualTreeStatsHandler(IDualTeamService dualTeam, ICacheService cache, IDailyPointsHistoryService foto)
    {
        _dualTeam = dualTeam;
        _cache    = cache;
        _foto     = foto;
    }

    public async Task<Result<DualTreeStatsDto>> Handle(GetDualTreeStatsQuery request, CancellationToken ct)
    {
        var memberId = request.NodeMemberId;

        // Un dia pasado sale de la foto diaria (una lectura por la clave): no se guarda en cache. El tope es el del rango
        // que se perseguia ese dia, igual que en el admin (el mismo servicio).
        if (request.Day is DateTime dia)
        {
            var piernas = await _foto.GetLegsWithCapAsync(memberId, dia, ct);
            return Result<DualTreeStatsDto>.Success(new DualTreeStatsDto
            {
                LeftLegPoints  = piernas.Left,
                RightLegPoints = piernas.Right,
                NextRankLegCap = piernas.NextRankLegCap,
                NextRankName   = piernas.NextRankName
            });
        }
        var cacheKey = CacheKeys.DualTreeStats(memberId);

        var cached = await _cache.GetAsync<DualTreeStatsDto>(cacheKey, ct);
        if (cached is not null)
            return Result<DualTreeStatsDto>.Success(cached);

        var stats = await _dualTeam.GetDualTreeStatsAsync(memberId, ct);
        var dto   = new DualTreeStatsDto
        {
            LeftLegPoints  = stats.LeftLegPoints,
            RightLegPoints = stats.RightLegPoints,
            NextRankLegCap = stats.NextRankLegCap,
            NextRankName   = stats.NextRankName
        };

        await _cache.SetAsync(cacheKey, dto, CacheKeys.DualTreeStatsTtl, ct);
        return Result<DualTreeStatsDto>.Success(dto);
    }
}
