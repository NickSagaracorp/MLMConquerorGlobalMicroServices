using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateFastStartBonus;

/// <summary>
/// Endpoint manual del Fast Start (POST calculate/fast-start-bonus). Antes pagaba con otra regla (monto completo,
/// sin retener, sin exigir dos reclutas, decidido por ProductCommissions y LevelNo). Ahora evalua al patrocinador
/// del comprador con la regla vigente, <see cref="FastStartReglas"/>, la misma del alta, el barrido y el relleno del
/// admin: dos reclutas Elite/Turbo activos a la vez en una ventana abierta, mitad ya y mitad retenida hasta la
/// recompra, cada ventana una vez y las ventanas 2 y 3 perdidas si la 1 se gano en la extendida. Es idempotente.
/// </summary>
public class CalculateFastStartBonusHandler
    : IRequestHandler<CalculateFastStartBonusCommand, Result<CalculationResultResponse>>
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ICurrentUserService _currentUser;

    public CalculateFastStartBonusHandler(AppDbContext db, IDateTimeProvider dateTime, ICurrentUserService currentUser)
    {
        _db = db;
        _dateTime = dateTime;
        _currentUser = currentUser;
    }

    public async Task<Result<CalculationResultResponse>> Handle(
        CalculateFastStartBonusCommand command, CancellationToken ct)
    {
        var now = _dateTime.Now;

        var order = await _db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == command.OrderId
                                   && o.MemberId == command.BuyerMemberId
                                   && o.Status == Domain.Entities.Orders.OrderStatus.Completed, ct);

        if (order is null)
            return Result<CalculationResultResponse>.Failure(
                "ORDER_NOT_FOUND", $"Completed order '{command.OrderId}' for member '{command.BuyerMemberId}' not found.");

        CalculationResultResponse Nada(string motivo) => new()
        {
            CommissionType = "FastStartBonus", RecordsCreated = 0, TotalAmountCalculated = 0, PeriodDate = now,
            SkippedReasons = [motivo]
        };

        var nivel = await _db.GetHighestMembershipLevelIdAsync(command.OrderId, ct);
        if (!FastStartReglas.NivelesQueCuentan.Contains(nivel))
            return Result<CalculationResultResponse>.Success(Nada("Only Elite/Turbo signups count toward the Fast Start Bonus."));

        var sponsorMemberId = await _db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == command.BuyerMemberId)
            .Select(m => m.SponsorMemberId)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(sponsorMemberId))
            return Result<CalculationResultResponse>.Success(Nada("Buyer has no sponsor."));

        var (pagos, asientos) = await FastStartReglas.CalcularPatrocinadorAsync(
            _db, sponsorMemberId, now, _currentUser.UserId ?? "system",
            pedidoDeOrigen: async pago => pago.R2.MemberId == command.BuyerMemberId
                ? command.OrderId
                : await FastStartReglas.UltimoPedidoAsync(_db, pago.R2.MemberId, ct)
                  ?? $"ENGINE-{sponsorMemberId}-W{pago.Ventana}-{now:yyyyMMddHHmm}",
            ct: ct);

        if (pagos.Count == 0)
            return Result<CalculationResultResponse>.Success(Nada(
                "No open Fast Start window qualifies (needs 2 Elite/Turbo members active at the same time), or it was already earned."));

        await _db.SaveChangesAsync(ct);

        return Result<CalculationResultResponse>.Success(new CalculationResultResponse
        {
            CommissionType        = "FastStartBonus",
            RecordsCreated        = asientos.Count,
            TotalAmountCalculated = asientos.Where(e => e.Status == CommissionEarningStatus.Pending).Sum(e => e.Amount),
            PeriodDate            = now
        });
    }
}
