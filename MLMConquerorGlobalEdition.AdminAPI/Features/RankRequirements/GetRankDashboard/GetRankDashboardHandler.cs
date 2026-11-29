using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.RankRequirements;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.AdminAPI.Features.RankRequirements.GetRankDashboard;

/// <summary>
/// Panel global de rangos (GET api/v1/admin/rank-definitions/dashboard, una sola ruta en RankDefinitionsController).
/// Cuenta en SQL los miembros por rango vigente (MemberRankQueries.CurrentRankRows): no trae a memoria una fila por
/// miembro, como hacia la copia del controlador.
/// </summary>
public class GetRankDashboardHandler : IRequestHandler<GetRankDashboardQuery, Result<RankDashboardDto>>
{
    private readonly AppDbContext _db;

    public GetRankDashboardHandler(AppDbContext db) => _db = db;

    public async Task<Result<RankDashboardDto>> Handle(GetRankDashboardQuery request, CancellationToken cancellationToken)
    {
        var ranks = await _db.RankDefinitions
            .AsNoTracking()
            .Where(r => r.Status == RankDefinitionStatus.Active)
            .OrderBy(r => r.SortOrder)
            .Select(r => new { r.Id, r.Name, r.SortOrder })
            .ToListAsync(cancellationToken);

        var counts = await _db.CurrentRankRows()
            .GroupBy(h => h.RankDefinitionId)
            .Select(g => new { RankId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RankId, x => x.Count, cancellationToken);

        // Todos los miembros con historial, tambien los de un rango ya inactivo: es la base del porcentaje y de los sin rango.
        var totalRanked = counts.Values.Sum();
        var totalMembers = await _db.MemberProfiles.AsNoTracking().CountAsync(cancellationToken);

        var rows = ranks.Select(r =>
        {
            var count = counts.GetValueOrDefault(r.Id);
            return new RankMemberCountDto
            {
                RankId = r.Id,
                RankName = r.Name,
                MemberCount = count,
                Percentage = totalRanked > 0 ? Math.Round((decimal)count / totalRanked * 100, 2) : 0m
            };
        }).ToList();

        return Result<RankDashboardDto>.Success(new RankDashboardDto
        {
            Stats = new RankDashboardStatsDto
            {
                TotalMembers = totalRanked,
                TotalRanks = ranks.Count,
                HighestRankName = ranks.OrderByDescending(r => r.SortOrder).FirstOrDefault(r => counts.GetValueOrDefault(r.Id) > 0)?.Name,
                UnrankedCount = Math.Max(0, totalMembers - totalRanked)
            },
            Rows = rows
        });
    }
}
