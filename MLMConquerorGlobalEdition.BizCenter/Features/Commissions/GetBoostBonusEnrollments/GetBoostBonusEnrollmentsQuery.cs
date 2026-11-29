using MediatR;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Commissions.GetBoostBonusEnrollments;

/// <summary>Las altas Elite/Turbo de la semana de <paramref name="Week"/> en el equipo, y si cada una le cuenta.</summary>
public record GetBoostBonusEnrollmentsQuery(DateTime? Week = null) : IRequest<Result<BoostEnrollmentsView>>;
