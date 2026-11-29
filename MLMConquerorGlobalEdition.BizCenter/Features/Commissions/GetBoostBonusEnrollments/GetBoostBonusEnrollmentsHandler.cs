using MediatR;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;
using ICurrentUserService = MLMConquerorGlobalEdition.BizCenter.Services.ICurrentUserService;

namespace MLMConquerorGlobalEdition.BizCenter.Features.Commissions.GetBoostBonusEnrollments;

public class GetBoostBonusEnrollmentsHandler
    : IRequestHandler<GetBoostBonusEnrollmentsQuery, Result<BoostEnrollmentsView>>
{
    private readonly ICommissionsService _service;
    private readonly ICurrentUserService _currentUser;

    public GetBoostBonusEnrollmentsHandler(ICommissionsService service, ICurrentUserService currentUser)
    {
        _service     = service;
        _currentUser = currentUser;
    }

    public async Task<Result<BoostEnrollmentsView>> Handle(GetBoostBonusEnrollmentsQuery request, CancellationToken ct)
        => Result<BoostEnrollmentsView>.Success(
            await _service.GetBoostBonusEnrollmentsAsync(_currentUser.MemberId, request.Week, ct));
}
