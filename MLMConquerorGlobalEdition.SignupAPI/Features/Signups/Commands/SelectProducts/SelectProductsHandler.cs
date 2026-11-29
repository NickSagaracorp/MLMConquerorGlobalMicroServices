using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.Services;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SelectProducts;

/// <summary>
/// Phase 2 of the signup wizard — add or replace the product selection on a pending order.
/// Validates that selected products are allowed for the member's country when mappings exist.
/// </summary>
public class SelectProductsHandler : IRequestHandler<SelectProductsCommand, Result<bool>>
{
    private readonly AppDbContext      _db;
    private readonly IDateTimeProvider _dateTime;

    public SelectProductsHandler(AppDbContext db, IDateTimeProvider dateTime)
    {
        _db       = db;
        _dateTime = dateTime;
    }

    public async Task<Result<bool>> Handle(SelectProductsCommand command, CancellationToken ct)
    {
        var order = await _db.Orders
            .FirstOrDefaultAsync(o => o.Id == command.SignupId && o.Status == OrderStatus.Pending, ct);

        if (order is null)
        {
            // Un alta ya completada (p. ej. por un QR tardío) no es "no encontrada": está pagada y activa.
            // Solo si es el pedido de un alta: el 409 no puede servir para averiguar si un id cualquiera existe.
            var completed = await SignupEnrollmentOrder.GetStatusAsync(_db, command.SignupId, ct) == OrderStatus.Completed;
            return completed
                ? Result<bool>.Failure(SignupOrderClaim.SignupAlreadySettledCode, "This signup is already paid and active. Please sign in.")
                : Result<bool>.Failure("SIGNUP_NOT_FOUND", "Pending signup not found.");
        }

        var member = await _db.MemberProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.MemberId == order.MemberId, ct);

        if (member is null)
            return Result<bool>.Failure("MEMBER_NOT_FOUND", "Associated member not found.");

        // Resolve country-product restrictions (Iso2 stored in MemberProfile.Country)
        var iso2 = member.Country?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(iso2))
        {
            var countryId = await _db.Countries
                .AsNoTracking()
                .Where(c => c.Iso2 == iso2)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(ct);

            if (countryId is not null)
            {
                var allowedProductIds = await _db.CountryProducts
                    .AsNoTracking()
                    .Where(cp => cp.CountryId == countryId && cp.IsActive)
                    .Select(cp => cp.ProductId)
                    .ToListAsync(ct);

                if (allowedProductIds.Count > 0)
                {
                    var disallowed = command.Request.ProductIds
                        .Where(id => !allowedProductIds.Contains(id))
                        .ToList();

                    if (disallowed.Count > 0)
                        return Result<bool>.Failure(
                            "PRODUCT_NOT_ALLOWED_IN_COUNTRY",
                            $"The following products are not available for your country: {string.Join(", ", disallowed)}.");
                }
            }
        }

        var products = await _db.Products
            .AsNoTracking()
            .Where(p => command.Request.ProductIds.Contains(p.Id) && p.IsActive)
            .ToListAsync(ct);

        if (products.Count == 0)
            return Result<bool>.Failure("NO_VALID_PRODUCTS", "None of the selected products are valid or active.");

        var now = _dateTime.Now;

        var existingDetails = await _db.OrderDetails
            .Where(d => d.OrderId == order.Id)
            .ToListAsync(ct);
        _db.OrderDetails.RemoveRange(existingDetails);

        var newDetails = products.Select(p => new OrderDetail
        {
            OrderId      = order.Id,
            ProductId    = p.Id,
            Quantity     = 1,
            // Decisión de Nick: el alta cobra la cuota de alta y la primera mensualidad. La pantalla muestra
            // este mismo total con su desglose (GetProductsHandler).
            UnitPrice    = p.SetupFee + p.MonthlyFee,
            CreatedBy    = member.Email,
            CreationDate = now
        }).ToList();

        await _db.OrderDetails.AddRangeAsync(newDetails, ct);

        order.TotalAmount    = products.Sum(p => p.SetupFee + p.MonthlyFee);

        // El nivel de la suscripción sale de lo que se compra (el más alto de los productos, la regla de
        // OrderMembershipLevelQueries), no del cuerpo de la fase 1: los bonos usan el nivel del pedido y la
        // suscripción tiene que decir lo mismo. Sin productos de membresía se deja el de la fase 1.
        var productLevel = products.Where(p => p.MembershipLevelId.HasValue)
            .Select(p => p.MembershipLevelId!.Value).DefaultIfEmpty(0).Max();
        if (productLevel > 0 && order.MembershipSubscriptionId is not null)
        {
            var subscription = await _db.MembershipSubscriptions
                .FirstOrDefaultAsync(s => s.Id == order.MembershipSubscriptionId, ct);
            if (subscription is not null && subscription.MembershipLevelId != productLevel)
            {
                var level = await _db.MembershipLevels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == productLevel, ct);
                if (level is null)
                    return Result<bool>.Failure("MEMBERSHIP_LEVEL_NOT_FOUND",
                        "The membership level of the selected products does not exist.");
                subscription.MembershipLevelId = productLevel;
                subscription.IsFree            = level.IsFree;
                subscription.IsAutoRenew       = level.IsAutoRenew;
                subscription.LastUpdateDate    = now;
                subscription.LastUpdateBy      = member.Email;
            }
        }
        order.LastUpdateDate = now;
        order.LastUpdateBy   = member.Email;

        await _db.SaveChangesAsync(ct);

        // El nivel de alta con los productos ya guardados (ComputeAsync lee la base). El perfil de arriba
        // va sin seguimiento: se carga seguido para asignarlo.
        var perfil = await _db.MemberProfiles.FirstAsync(m => m.MemberId == order.MemberId, ct);
        await SignupMembershipLevel.RefreshAsync(_db, perfil, ct);
        await _db.SaveChangesAsync(ct);

        return Result<bool>.Success(true);
    }
}
