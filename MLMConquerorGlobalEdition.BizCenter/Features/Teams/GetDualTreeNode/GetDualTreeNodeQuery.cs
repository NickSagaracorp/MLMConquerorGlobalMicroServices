using MediatR;
using MLMConquerorGlobalEdition.BizCenter.DTOs.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetDualTreeNode;

/// <param name="Day">Un dia pasado: puntos y estado de cada nodo de la foto diaria de ese dia. Null: los de ahora.</param>
public record GetDualTreeNodeQuery(string NodeMemberId, DateTime? Day = null)
    : IRequest<Result<DualTreeNodeDto>>;
