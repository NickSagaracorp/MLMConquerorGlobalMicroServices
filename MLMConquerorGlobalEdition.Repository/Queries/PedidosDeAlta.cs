using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Queries;

/// <summary>
/// Que pedido es el de ALTA de un miembro, con un criterio explicito: su primer pedido con productos de membresia,
/// por OrderDate, CreationDate e Id. Es la misma regla con la que <see cref="SignupMembershipLevel"/> guarda el
/// nivel de alta. Las renovaciones (Billing), las subidas de nivel y cualquier pedido posterior con un producto de
/// membresia quedan fuera aunque terminen en Completed. No se filtra por estado: el pedido del alta es el primero
/// aunque se haya cobrado despues.
/// </summary>
/// <remarks>
/// Lo usan los bonos que se pagan una vez por alta (Member Bonus y Builder Bonus) en el barrido y en la ruta
/// manual del motor. Antes el barrido suponia que las renovaciones nunca quedan en Completed.
/// </remarks>
public static class PedidosDeAlta
{
    /// <summary>Solo los pedidos de <paramref name="pedidos"/> que son el pedido de alta de su miembro.</summary>
    public static IQueryable<Orders> SoloDeAlta(this IQueryable<Orders> pedidos, AppDbContext db)
    {
        var conMembresia = db.Orders.AsNoTracking().Where(o =>
            db.OrderDetails.Any(od => od.OrderId == o.Id
                && db.Products.Any(p => p.Id == od.ProductId && p.MembershipLevelId != null)));

        return pedidos.Where(o => !conMembresia.Any(antes =>
            antes.MemberId == o.MemberId && antes.Id != o.Id
            && (antes.OrderDate < o.OrderDate
                || (antes.OrderDate == o.OrderDate
                    && (antes.CreationDate < o.CreationDate
                        || (antes.CreationDate == o.CreationDate && string.Compare(antes.Id, o.Id) < 0))))));
    }

    /// <summary>True si <paramref name="orderId"/> es el pedido de alta de su miembro.</summary>
    public static Task<bool> EsPedidoDeAltaAsync(this AppDbContext db, string orderId, CancellationToken ct = default) =>
        db.Orders.AsNoTracking().Where(o => o.Id == orderId).SoloDeAlta(db).AnyAsync(ct);
}
