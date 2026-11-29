using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Features.Commissions.PayCommissions;

/// <summary>
/// Marca comisiones Pending como Paid SIN desembolso ni reserva: no mueve dinero (el pago real es el payout). Por eso
/// el endpoint es solo de SuperAdmin, exige motivo y deja una fila de auditoria por comision (quien, cuando, monto,
/// estado anterior y motivo). No se cambia a pago real a proposito.
/// </summary>
public class PayCommissionsHandler : IRequestHandler<PayCommissionsCommand, Result<int>>
{
    /// <summary>Accion de la auditoria: pagada a mano, sin payout.</summary>
    public const string AuditAction = "MarkedPaidWithoutPayout";

    public const int MinReasonLength = 10;

    private readonly AppDbContext _db;
    private readonly ICurrentUserService _currentUser;
    private readonly IDateTimeProvider _dateTime;

    public PayCommissionsHandler(
        AppDbContext db,
        ICurrentUserService currentUser,
        IDateTimeProvider dateTime)
    {
        _db = db;
        _currentUser = currentUser;
        _dateTime = dateTime;
    }

    public async Task<Result<int>> Handle(
        PayCommissionsCommand request, CancellationToken cancellationToken)
    {
        if (request.Request.CommissionIds is null || request.Request.CommissionIds.Count == 0)
            return Result<int>.Failure("NO_IDS_PROVIDED", "No commission IDs were provided.");

        var reason = request.Request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < MinReasonLength)
            return Result<int>.Failure("REASON_REQUIRED",
                $"A reason of at least {MinReasonLength} characters is required to mark commissions as paid without a payout.");

        var earnings = await _db.CommissionEarnings
            .Where(c => request.Request.CommissionIds.Contains(c.Id) &&
                        c.Status == CommissionEarningStatus.Pending)
            .ToListAsync(cancellationToken);

        var now = _dateTime.Now;
        var actor = _currentUser.UserId;
        foreach (var earning in earnings)
        {
            var antes = JsonSerializer.Serialize(new { Status = earning.Status.ToString(), earning.PaymentDate });
            earning.Status = CommissionEarningStatus.Paid;
            earning.PaymentDate = now;
            earning.LastUpdateDate = now;
            earning.LastUpdateBy = actor;

            // Mismo guardado que el cambio de estado: no hay comision pagada a mano sin su rastro.
            _db.AuditTracking.Add(new GeneralAuditTracking
            {
                EntityName = "CommissionEarning",
                EntityId   = earning.Id,
                Action     = AuditAction,
                OldValues  = antes,
                NewValues  = JsonSerializer.Serialize(new
                {
                    Status = earning.Status.ToString(), earning.PaymentDate, earning.Amount,
                    earning.BeneficiaryMemberId, earning.CommissionTypeId, Reason = reason, Payout = false
                }),
                ChangedBy  = actor ?? "admin",
                ChangedAt  = now
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        return Result<int>.Success(earnings.Count);
    }
}
