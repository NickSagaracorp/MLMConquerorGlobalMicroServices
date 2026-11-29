using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateFastStartBonus;

/// <summary>
/// Recalculo manual del Fast Start del patrocinador del comprador con la regla vigente (FastStartReglas, la misma
/// del alta y del barrido): mitad al calificar y mitad retenida hasta la recompra.
/// </summary>
public record CalculateFastStartBonusCommand(
    string OrderId,
    string BuyerMemberId
) : IRequest<Result<CalculationResultResponse>>;
