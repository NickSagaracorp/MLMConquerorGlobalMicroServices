using MediatR;
using MLMConquerorGlobalEdition.RankEngine.Features.EvaluateRank;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Services;

/// <summary>La evaluacion de rango de RankEngine (EvaluateRankHandler) para los jobs de rango que viven en Repository.</summary>
public sealed class EvaluadorDeRango : IEvaluadorDeRango
{
    private readonly IMediator _mediator;

    public EvaluadorDeRango(IMediator mediator) => _mediator = mediator;

    public async Task<bool> EvaluarAsync(string memberId, CancellationToken ct = default)
    {
        var result = await _mediator.Send(new EvaluateRankCommand(memberId), ct);
        return result.IsSuccess && result.Value?.RankAchieved == true;
    }
}
