using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

public sealed record RebillHoldResolution(
    int Released, decimal ReleasedAmount, int Expired, decimal ExpiredAmount, int StillWaiting);

/// <summary>
/// Resuelve las segundas mitades retenidas (<see cref="CommissionEarningStatus.OnHold"/>):
/// <list type="bullet">
/// <item>Si el miembro que la genero tiene un pedido de renovacion Completed (pedido ligado a una
/// suscripcion de membresia) despues de que se retuvo y no despues de la fecha limite, pasa a Pending
/// con la fecha de pago que le toca contada desde la recompra.</item>
/// <item>Si la fecha limite ya paso sin recompra, se cancela.</item>
/// </list>
/// Lo llaman el disparador de la recompra (para un miembro) y el barrido periodico (todos). Idempotente:
/// solo toca lo que sigue OnHold.
/// </summary>
public sealed class RebillHoldResolver
{
    private const int ChunkSize = 2_000;
    private const int BoostCategoryId = 4;

    private readonly AppDbContext _db;

    public RebillHoldResolver(AppDbContext db) => _db = db;

    public async Task<RebillHoldResolution> ResolveAsync(
        DateTime now, string? sourceMemberId = null, string actor = "rebill-holds", CancellationToken ct = default)
    {
        var query = _db.CommissionEarnings
            .Where(e => e.Status == CommissionEarningStatus.OnHold && e.SourceMemberId != null && e.RebillDeadline != null);
        if (sourceMemberId is not null)
            query = query.Where(e => e.SourceMemberId == sourceMemberId);

        var holds = await query.ToListAsync(ct);
        if (holds.Count == 0) return new RebillHoldResolution(0, 0m, 0, 0m, 0);

        var types = await _db.CommissionTypes.AsNoTracking()
            .Where(t => holds.Select(h => h.CommissionTypeId).Distinct().Contains(t.Id))
            .Select(t => new { t.Id, t.CommissionCategoryId, t.PaymentDelayDays })
            .ToDictionaryAsync(t => t.Id, ct);

        // Renovaciones de los miembros esperados desde la retencion mas antigua.
        var since = holds.Min(h => h.EarnedDate);
        var renewals = new Dictionary<string, List<(string OrderId, DateTime Date)>>(StringComparer.Ordinal);
        foreach (var part in holds.Select(h => h.SourceMemberId!).Distinct(StringComparer.Ordinal).Chunk(ChunkSize))
        {
            var rows = await _db.Orders.AsNoTracking()
                .Where(o => part.Contains(o.MemberId)
                         && o.Status == OrderStatus.Completed
                         && o.MembershipSubscriptionId != null
                         && o.OrderDate > since
                         && o.OrderDate <= now)
                .Select(o => new { o.MemberId, o.Id, o.OrderDate })
                .ToListAsync(ct);
            foreach (var r in rows)
            {
                if (!renewals.TryGetValue(r.MemberId, out var list)) renewals[r.MemberId] = list = [];
                list.Add((r.Id, r.OrderDate));
            }
        }

        int released = 0, expired = 0, waiting = 0;
        decimal releasedAmount = 0m, expiredAmount = 0m;

        foreach (var hold in holds)
        {
            var deadline = hold.RebillDeadline!.Value;
            var rebill = renewals.TryGetValue(hold.SourceMemberId!, out var list)
                ? list.Where(o => o.Date > hold.EarnedDate && o.Date <= deadline).OrderBy(o => o.Date).FirstOrDefault()
                : default;

            if (rebill.OrderId is not null)
            {
                types.TryGetValue(hold.CommissionTypeId, out var type);
                hold.Status = CommissionEarningStatus.Pending;
                hold.PaymentDate = type?.CommissionCategoryId == BoostCategoryId
                    ? CommissionPaymentDates.Boost(rebill.Date)
                    : rebill.Date.AddDays(type?.PaymentDelayDays ?? 0);
                hold.Notes = $"{hold.Notes} | liberada: recompra {rebill.OrderId} del {rebill.Date:yyyy-MM-dd}";
                hold.LastUpdateDate = now;
                hold.LastUpdateBy = actor;
                released++;
                releasedAmount += hold.Amount;
            }
            else if (deadline < now)
            {
                hold.Status = CommissionEarningStatus.Cancelled;
                hold.Notes = $"{hold.Notes} | perdida: sin recompra de {hold.SourceMemberId} en los {RebillHolds.GraceDays} dias de gracia";
                hold.LastUpdateDate = now;
                hold.LastUpdateBy = actor;
                expired++;
                expiredAmount += hold.Amount;
            }
            else
            {
                waiting++;
            }
        }

        if (released + expired > 0)
            await _db.SaveChangesAsync(ct);

        return new RebillHoldResolution(released, releasedAmount, expired, expiredAmount, waiting);
    }
}
