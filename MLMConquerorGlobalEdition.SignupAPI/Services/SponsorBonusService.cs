using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

public class SponsorBonusService : ISponsorBonusService
{
    private readonly AppDbContext _db;
    private readonly IQualificationService _qualification;

    public SponsorBonusService(AppDbContext db, IQualificationService qualification)
    {
        _db = db;
        _qualification = qualification;
    }

    /// <summary>
    /// Member Bonus y Builder Bonus del alta. La regla vive en <see cref="BonoDePatrocinio"/> (Repository) y es la
    /// misma del barrido BuilderBonusSweepJob y de la ruta manual del motor: tipo por categoria y nivel, promociones
    /// ancladas en la fecha del pedido y Builder diferencial por la linea del nodo vigente.
    /// </summary>
    public async Task ComputeAsync(
        string? sponsorMemberId,
        string newMemberId,
        string orderId,
        decimal orderTotal,
        string createdBy,
        DateTime now,
        CancellationToken ct)
        => await BonoDePatrocinio.CalcularPedidoAsync(
            _db, _qualification, sponsorMemberId, newMemberId, orderId, orderTotal, createdBy, now,
            comprobarQueEsAlta: false, ct);

    public async Task TryReverseAsync(
        string cancelledMemberId,
        string signupOrderId,
        string? reason,
        DateTime now,
        string actorId,
        CancellationToken ct)
    {
        var sponsorBonusTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsSponsorBonus)
            .Select(t => new { t.Id, t.ReverseId, t.PaymentDelayDays })
            .ToListAsync(ct);

        if (sponsorBonusTypes.Count == 0) return;

        var typeIds = sponsorBonusTypes.Select(t => t.Id).ToList();

        var earnings = await _db.CommissionEarnings
            .Where(e => e.SourceOrderId  == signupOrderId
                     && e.SourceMemberId == cancelledMemberId
                     && typeIds.Contains(e.CommissionTypeId))
            .ToListAsync(ct);

        if (earnings.Count == 0) return;

        var reverseNote = string.IsNullOrWhiteSpace(reason)
            ? "Cancellation within 14-day window."
            : reason.Trim();

        foreach (var earning in earnings)
        {
            if (earning.Status == CommissionEarningStatus.Pending)
            {
                earning.Cancel(reverseNote);
                earning.LastUpdateBy = actorId;
                continue;
            }

            if (earning.Status != CommissionEarningStatus.Paid) continue;

            var originalType = sponsorBonusTypes.First(t => t.Id == earning.CommissionTypeId);
            if (originalType.ReverseId == 0) continue;

            var reverseType = await _db.CommissionTypes
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == originalType.ReverseId && t.IsActive, ct);
            if (reverseType is null) continue;

            var reversalExists = await _db.CommissionEarnings
                .AnyAsync(e => e.SourceOrderId    == signupOrderId
                            && e.SourceMemberId   == cancelledMemberId
                            && e.CommissionTypeId == originalType.ReverseId, ct);
            if (reversalExists) continue;

            await _db.CommissionEarnings.AddAsync(new CommissionEarning
            {
                BeneficiaryMemberId = earning.BeneficiaryMemberId,
                SourceMemberId      = cancelledMemberId,
                SourceOrderId       = signupOrderId,
                CommissionTypeId    = originalType.ReverseId,
                Amount              = -earning.Amount,
                Status              = CommissionEarningStatus.Pending,
                EarnedDate          = now,
                PaymentDate         = now.AddDays(reverseType.PaymentDelayDays),
                PeriodDate          = now.Date,
                Notes               = $"Reversal of earning {earning.Id} — {reverseNote}",
                CreatedBy           = actorId,
                CreationDate        = now,
                LastUpdateDate      = now
            }, ct);
        }
    }
}
