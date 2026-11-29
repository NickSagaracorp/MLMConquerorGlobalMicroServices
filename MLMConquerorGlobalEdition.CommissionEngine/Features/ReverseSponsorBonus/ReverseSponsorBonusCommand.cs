using MediatR;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.ReverseSponsorBonus;

/// <summary>
/// Reverses ALL the commissions of a signup (Member Bonus, Builder of every level, Fast Start and Boost) when the
/// signup was charged 14 days ago or less (SignupCommissionReversal).
/// - Pending / OnHold commission -> cancelled in place.
/// - Paid commission             -> new negative-amount earning (CommissionType.ReverseId, or the same type when it has none).
/// Idempotent - safe to call multiple times for the same order.
/// </summary>
public record ReverseSponsorBonusCommand(
    string CancelledMemberId,
    string SignupOrderId,
    string? Reason
) : IRequest<Result<CalculationResultResponse>>;
