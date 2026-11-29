using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.ReverseSponsorBonus;

/// <summary>
/// Ruta manual del reverso del alta. Usa la misma logica que la cancelacion, la devolucion, el contracargo y el admin
/// (<see cref="SignupCommissionReversal"/>): revierte TODAS las comisiones del alta (Member, Builder de todos los niveles,
/// Fast Start y Boost), solo si el pedido es el del alta del miembro y su cobro fue hace 14 dias o menos.
/// </summary>
public class ReverseSponsorBonusHandler
    : IRequestHandler<ReverseSponsorBonusCommand, Result<CalculationResultResponse>>
{
    private const string CommissionTypeName = "SponsorBonusReversal";

    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;

    public ReverseSponsorBonusHandler(
        AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        ReverseSponsorBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;

        var orderExists = await _db.Orders.AsNoTracking().AnyAsync(o => o.Id == command.SignupOrderId, ct);
        if (!orderExists)
            return Result<CalculationResultResponse>.Failure(
                "ORDER_NOT_FOUND", $"Order '{command.SignupOrderId}' not found.");

        var reason = string.IsNullOrWhiteSpace(command.Reason)
            ? "Cancellation within 14-day chargeback window."
            : command.Reason.Trim();

        var result = await new SignupCommissionReversal(_db).ReverseAsync(
            command.CancelledMemberId, reason, now, _currentUser.UserId ?? "system", ct, orderId: command.SignupOrderId);

        var skipped = new List<string>();
        switch (result.Outcome)
        {
            case SignupReversalOutcome.NoSignupOrder:
            case SignupReversalOutcome.NotSignupOrder:
                skipped.Add($"Order '{command.SignupOrderId}' is not the signup order of member '{command.CancelledMemberId}'.");
                break;
            case SignupReversalOutcome.OutsideWindow:
                skipped.Add($"Order '{command.SignupOrderId}' is outside the {SignupCommissionReversal.WindowDays}-day reversal window " +
                            $"(charged {result.ChargedAt:yyyy-MM-dd HH:mm}).");
                break;
            default:
                if (result.Cancelled + result.CounterEntries == 0 && result.Skipped.Count == 0)
                    skipped.Add($"No commission to reverse for order '{command.SignupOrderId}'.");
                if (result.Cancelled > 0)
                    skipped.Add($"{result.Cancelled} pending or on-hold earning(s) cancelled in place.");
                skipped.AddRange(result.Skipped);
                await _db.SaveChangesAsync(ct);
                break;
        }

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType        = CommissionTypeName,
            RecordsCreated        = result.CounterEntries,
            TotalAmountCalculated = result.CounterAmount,
            PeriodDate            = now,
            SkippedReasons        = skipped
        });
    }
}
