using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Teams;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;
using ICurrentUserService = MLMConquerorGlobalEdition.BizCenter.Services.ICurrentUserService;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetVisualizerChildren;

/// <summary>
/// BizCenter "visualizer children" — performs the BizCenter-only ownership check
/// (parent must be in the current member's subtree) then delegates the data
/// query to <see cref="IEnrollmentTeamService"/>.
/// </summary>
public class GetVisualizerChildrenHandler
    : IRequestHandler<GetVisualizerChildrenQuery, Result<IEnumerable<EnrollmentVisualizerNodeDto>>>
{
    private readonly AppDbContext           _db;
    private readonly IEnrollmentTeamService _service;
    private readonly ICurrentUserService    _currentUser;
    private readonly IDailyPointsHistoryService _foto;

    public GetVisualizerChildrenHandler(
        AppDbContext db,
        IEnrollmentTeamService service,
        ICurrentUserService currentUser,
        IDailyPointsHistoryService foto)
    {
        _db          = db;
        _service     = service;
        _currentUser = currentUser;
        _foto        = foto;
    }

    public async Task<Result<IEnumerable<EnrollmentVisualizerNodeDto>>> Handle(
        GetVisualizerChildrenQuery request, CancellationToken ct)
    {
        var currentMemberId = _currentUser.MemberId;

        // Ownership check — parent must be the current user or somewhere in their subtree.
        if (request.ParentMemberId != currentMemberId)
        {
            // Por el Node vigente del que mira; sin nodo no hay subárbol (falla cerrado).
            var me = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(currentMemberId, ct);
            var isInSubtree = me is not null
                && await _db.GenealogyTree.AsNoTracking()
                    .CurrentUnder(me)
                    .AnyAsync(g => g.MemberId == request.ParentMemberId, ct);
            if (!isInSubtree)
                return Result<IEnumerable<EnrollmentVisualizerNodeDto>>
                    .Failure("VISUALIZER_ACCESS_DENIED",
                             "The requested member is not within your enrollment subtree.");
        }

        var children = await _service.GetVisualizerChildrenAsync(request.ParentMemberId, ct);
        if (request.Day is DateTime dia) await _foto.ApplyToVisualizerAsync(children, dia, ct);
        var dtos = children.Select(c => new EnrollmentVisualizerNodeDto
        {
            MemberId    = c.MemberId,
            FullName    = c.FullName,
            StatusCode  = c.StatusCode,
            Points      = c.Points,
            HasChildren = c.HasChildren
        });
        return Result<IEnumerable<EnrollmentVisualizerNodeDto>>.Success(dtos);
    }
}
