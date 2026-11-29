using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// La promocion que cubre un pedido de alta, ya resuelta: la regla de producto (ProductCommissionPromos, que pide
/// AmountPromo por categoria) y los multiplicadores de la promo corporativa.
/// </summary>
public sealed record PromoDelAlta(
    string PromoId,
    string Titulo,
    bool ProductoSponsor,
    bool ProductoBuilder,
    bool ProductoBuilderTurbo,
    int SponsorMultiplier,
    int BuilderMultiplier);

/// <summary>Una ganancia por pagar del Member Bonus o del Builder Bonus.</summary>
public sealed record PagoDePatrocinio(string BeneficiaryMemberId, CommissionType Tipo, decimal Monto, string? NotaPromo);

/// <summary>
/// Member Bonus (categoria 1) y Builder Bonus (categorias 6 y 7) de un pedido de alta: UNA regla que usan el alta
/// (SponsorBonusService del SignupAPI), el barrido de cada 10 minutos (BuilderBonusSweepJob) y la ruta manual del
/// motor (CalculateSponsorBonusHandler). Antes habia tres copias con reglas distintas: la ruta manual elegia el tipo
/// sin categoria (podia pagar un Builder como Member Bonus) y cada via aplicaba las promociones a su manera.
/// </summary>
/// <remarks>
/// <para><b>Tipo.</b> Member Bonus = el tipo activo IsSponsorBonus de categoria 1 con LevelNo = nivel del pedido (el
/// de menor Id si hubiera dos). Builder = por categoria 6 y 7, el de mayor LifeTimeRank que no pase el rango de por
/// vida del upline. Turbo paga solo las filas de Turbo (LevelNo 4), no tambien las de Elite.</para>
/// <para><b>Promociones</b> (<see cref="Monto"/>), ancladas en la fecha del pedido de alta (Orders.OrderDate), no en el
/// momento del calculo: si la promo que cubre esa fecha tiene una regla de producto para un producto del pedido con
/// el disparador de la categoria, se paga AmountPromo (y si AmountPromo es nulo o 0, el monto estandar: nunca 0);
/// si no, el multiplicador de la promo (SponsorBonusMultiplier para la categoria 1, BuilderBonusMultiplier para 6 y
/// 7) cuando es mayor que 1. Si varias promos cubren la fecha, gana la de inicio mas reciente que afecte al pedido.</para>
/// <para><b>Builder diferencial.</b> Del patrocinador hacia la raiz, cada upline Calificado cobra su tramo menos lo ya
/// pagado debajo; quien no esta calificado se salta sin mover lo pagado, asi su parte sube.</para>
/// </remarks>
public static class BonoDePatrocinio
{
    public const int CategoriaMemberBonus  = 1;
    public const int CategoriaBuilder      = 6;
    public const int CategoriaBuilderTurbo = 7;

    /// <summary>Niveles de membresia que pagan: VIP, Elite y Turbo. Lifestyle Ambassador (1) no.</summary>
    public static readonly int[] NivelesQuePagan = [2, 3, 4];

    /// <summary>Los tipos que entran en la regla: activos y marcados IsSponsorBonus.</summary>
    public static IQueryable<CommissionType> Tipos(AppDbContext db) =>
        db.CommissionTypes.AsNoTracking().Where(t => t.IsActive && t.IsSponsorBonus);

    /// <summary>El monto de un tipo para un pedido, con la promo que lo cubre (o ninguna).</summary>
    public static (decimal Monto, string? Nota) Monto(CommissionType tipo, PromoDelAlta? promo, decimal totalPedido)
    {
        var estandar = tipo.Amount ?? Math.Round(totalPedido * tipo.Percentage / 100m, 2);
        if (promo is null) return (estandar, null);

        var porProducto = tipo.CommissionCategoryId switch
        {
            CategoriaMemberBonus  => promo.ProductoSponsor,
            CategoriaBuilder      => promo.ProductoBuilder,
            CategoriaBuilderTurbo => promo.ProductoBuilderTurbo,
            _                     => false
        };
        if (porProducto)
            return tipo.AmountPromo is > 0m
                ? (tipo.AmountPromo.Value, $"monto de promo '{promo.Titulo}' ({promo.PromoId})")
                : (estandar, null);

        var multiplicador = tipo.CommissionCategoryId == CategoriaMemberBonus ? promo.SponsorMultiplier : promo.BuilderMultiplier;
        return multiplicador > 1
            ? (estandar * multiplicador, $"{multiplicador}× promo '{promo.Titulo}' ({promo.PromoId})")
            : (estandar, null);
    }

    /// <summary>
    /// Lo que hay que pagar por un pedido de alta (funcion pura). <paramref name="cadena"/> es el patrocinador
    /// directo primero y despues sus ascendientes, del mas cercano a la raiz, cada uno con su rango de por vida.
    /// <paramref name="yaExiste"/> dice si ya hay ganancia de ese tipo para ese beneficiario en este pedido.
    /// </summary>
    public static List<PagoDePatrocinio> Calcular(
        string sponsorMemberId,
        int nivel,
        decimal totalPedido,
        IReadOnlyCollection<CommissionType> tipos,
        IReadOnlyList<(string MemberId, int Rango)> cadena,
        IReadOnlyDictionary<string, bool> calificados,
        Func<int, string, bool> yaExiste,
        PromoDelAlta? promo)
    {
        var pagos = new List<PagoDePatrocinio>();
        if (string.IsNullOrEmpty(sponsorMemberId) || !NivelesQuePagan.Contains(nivel)) return pagos;

        var memberBonus = tipos
            .Where(t => t.CommissionCategoryId == CategoriaMemberBonus && t.LevelNo == nivel)
            .OrderBy(t => t.Id)
            .FirstOrDefault();
        if (memberBonus is not null)
        {
            var (monto, nota) = Monto(memberBonus, promo, totalPedido);
            if (monto > 0 && !yaExiste(memberBonus.Id, sponsorMemberId))
                pagos.Add(new PagoDePatrocinio(sponsorMemberId, memberBonus, monto, nota));
        }

        var pagadoDebajo = new Dictionary<int, decimal>();
        foreach (var (memberId, rango) in cadena)
        {
            if (!calificados.GetValueOrDefault(memberId)) continue;

            foreach (var categoria in new[] { CategoriaBuilder, CategoriaBuilderTurbo })
            {
                var tramo = tipos
                    .Where(t => t.CommissionCategoryId == categoria && t.LevelNo == nivel && t.LifeTimeRank <= rango)
                    .OrderByDescending(t => t.LifeTimeRank).ThenBy(t => t.Id)
                    .FirstOrDefault();
                if (tramo is null) continue;

                var (monto, nota) = Monto(tramo, promo, totalPedido);
                if (monto <= 0) continue;

                pagadoDebajo.TryGetValue(categoria, out var debajo);
                if (yaExiste(tramo.Id, memberId))
                {
                    // Ya pagado: avanza lo pagado debajo para que los de arriba calculen bien.
                    pagadoDebajo[categoria] = monto;
                    continue;
                }

                var diferencial = monto - debajo;
                if (diferencial <= 0) continue;

                pagos.Add(new PagoDePatrocinio(memberId, tramo, diferencial, nota));
                pagadoDebajo[categoria] = monto;
            }
        }
        return pagos;
    }

    /// <summary>La ganancia de un pago, con la nota del pedido y, si la hubo, la de la promo.</summary>
    public static CommissionEarning Asiento(
        PagoDePatrocinio pago, string sourceMemberId, string orderId, string orderNo, string nombre,
        DateTime ahora, string createdBy) => new()
    {
        BeneficiaryMemberId = pago.BeneficiaryMemberId,
        SourceMemberId      = sourceMemberId,
        SourceOrderId       = orderId,
        CommissionTypeId    = pago.Tipo.Id,
        Amount              = pago.Monto,
        Status              = CommissionEarningStatus.Pending,
        EarnedDate          = ahora,
        PaymentDate         = ahora.AddDays(pago.Tipo.PaymentDelayDays),
        PeriodDate          = ahora.Date,
        Notes               = $"Order {orderNo} — {nombre} ({sourceMemberId})"
                              + (pago.NotaPromo is null ? "" : $" — {pago.NotaPromo}"),
        CreatedBy           = createdBy,
        CreationDate        = ahora,
        LastUpdateDate      = ahora
    };

    /// <summary>
    /// La promo que cubre cada pedido en su fecha (ver <see cref="BonoDePatrocinio"/>). Los pedidos sin promo no
    /// aparecen. Dos lecturas para todo el lote.
    /// </summary>
    public static async Task<Dictionary<string, PromoDelAlta>> PromosAsync(
        AppDbContext db, IReadOnlyCollection<(string OrderId, DateTime Fecha)> pedidos, CancellationToken ct = default)
    {
        var resultado = new Dictionary<string, PromoDelAlta>(StringComparer.Ordinal);
        if (pedidos.Count == 0) return resultado;

        var desde = pedidos.Min(p => p.Fecha);
        var hasta = pedidos.Max(p => p.Fecha);
        var promos = await db.CorporatePromos.AsNoTracking()
            .Where(p => p.IsActive && p.StartDate <= hasta && p.EndDate >= desde)
            .Select(p => new { p.Id, p.Title, p.StartDate, p.EndDate, p.SponsorBonusMultiplier, p.BuilderBonusMultiplier })
            .ToListAsync(ct);
        if (promos.Count == 0) return resultado;

        var promoIds = promos.Select(p => p.Id).ToList();
        var orderIds = pedidos.Select(p => p.OrderId).Distinct().ToList();
        // Dos pasos y la clave sombra CorporatePromoId1: el FK de ProductCommissionPromo es long y el Id de la promo string.
        var reglas = await (
            from od  in db.OrderDetails.AsNoTracking()
            join pcp in db.ProductCommissionPromos.AsNoTracking() on od.ProductId equals pcp.ProductId
            where orderIds.Contains(od.OrderId)
               && promoIds.Contains(EF.Property<string>(pcp, "CorporatePromoId1"))
            select new
            {
                od.OrderId,
                PromoId = EF.Property<string>(pcp, "CorporatePromoId1"),
                pcp.TriggerSponsorBonus,
                pcp.TriggerBuilderBonus,
                pcp.TriggerBuilderBonusTurbo
            }).ToListAsync(ct);
        var reglasPorPedido = reglas.ToLookup(r => (r.OrderId, r.PromoId));

        foreach (var (orderId, fecha) in pedidos)
        {
            foreach (var p in promos.Where(p => p.StartDate <= fecha && p.EndDate >= fecha)
                                    .OrderByDescending(p => p.StartDate).ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                var deEste = reglasPorPedido[(orderId, p.Id)].ToList();
                if (deEste.Count == 0 && p.SponsorBonusMultiplier <= 1 && p.BuilderBonusMultiplier <= 1) continue;

                resultado[orderId] = new PromoDelAlta(
                    p.Id, p.Title,
                    deEste.Any(r => r.TriggerSponsorBonus),
                    deEste.Any(r => r.TriggerBuilderBonus),
                    deEste.Any(r => r.TriggerBuilderBonusTurbo),
                    p.SponsorBonusMultiplier,
                    p.BuilderBonusMultiplier);
                break;
            }
        }
        return resultado;
    }

    /// <summary>Rango de por vida (el SortOrder mas alto alcanzado) de cada miembro; 0 si no tiene.</summary>
    public static async Task<Dictionary<string, int>> RangosDePorVidaAsync(
        AppDbContext db, IReadOnlyCollection<string> memberIds, CancellationToken ct = default)
    {
        var ids = memberIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<string, int>(StringComparer.Ordinal);
        return await db.MemberRankHistories.AsNoTracking()
            .Where(r => ids.Contains(r.MemberId))
            .Join(db.RankDefinitions.AsNoTracking(), h => h.RankDefinitionId, d => d.Id, (h, d) => new { h.MemberId, d.SortOrder })
            .GroupBy(x => x.MemberId)
            .Select(g => new { MemberId = g.Key, Rango = g.Max(x => x.SortOrder) })
            .ToDictionaryAsync(x => x.MemberId, x => x.Rango, StringComparer.Ordinal, ct);
    }

    /// <summary>Resultado del calculo de un pedido: lo agregado al contexto o por que no se calculo.</summary>
    public sealed record Resultado(List<CommissionEarning> Creadas, string? Omitido, bool SinTipos, bool MemberBonusYaRegistrado);

    /// <summary>
    /// Calcula un pedido y agrega sus ganancias al contexto SIN guardar (guarda quien llama). Lo usan el alta y la
    /// ruta manual del motor. Con <paramref name="comprobarQueEsAlta"/>, un pedido que no es el de alta del miembro
    /// (<see cref="PedidosDeAlta"/>) no paga; el alta no lo comprueba porque activa, por definicion, el pedido de alta.
    /// </summary>
    public static async Task<Resultado> CalcularPedidoAsync(
        AppDbContext db,
        IQualificationService calificacion,
        string? sponsorMemberId,
        string newMemberId,
        string orderId,
        decimal totalPedido,
        string createdBy,
        DateTime ahora,
        bool comprobarQueEsAlta,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(sponsorMemberId))
            return new Resultado([], "Member has no sponsor — no sponsor bonus to award.", false, false);

        var nivel = await db.GetHighestMembershipLevelIdAsync(orderId, ct);
        if (!NivelesQuePagan.Contains(nivel))
            return new Resultado([], "Lifestyle Ambassador signup does not trigger a Member Bonus.", false, false);

        if (comprobarQueEsAlta && !await db.EsPedidoDeAltaAsync(orderId, ct))
            return new Resultado([], $"Order '{orderId}' is not the member's signup order (renewal or later order).", false, false);

        var tipos = await Tipos(db).Where(t => t.LevelNo == nivel).ToListAsync(ct);
        if (tipos.Count == 0)
            return new Resultado([], null, true, false);

        var pedido = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.OrderNo, o.OrderDate })
            .FirstOrDefaultAsync(ct);
        var orderNo = pedido?.OrderNo ?? orderId;
        var fechaDelPedido = pedido is null || pedido.OrderDate == default ? ahora : pedido.OrderDate;

        var promo = (await PromosAsync(db, [(orderId, fechaDelPedido)], ct)).GetValueOrDefault(orderId);

        var tipoIds = tipos.Select(t => t.Id).ToList();
        var existentes = (await db.CommissionEarnings.AsNoTracking()
                .Where(e => e.SourceOrderId == orderId && tipoIds.Contains(e.CommissionTypeId))
                .Select(e => new { e.CommissionTypeId, e.BeneficiaryMemberId })
                .ToListAsync(ct))
            .Select(e => (e.CommissionTypeId, e.BeneficiaryMemberId))
            .ToHashSet();

        var nuevo = await db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == newMemberId)
            .Select(m => new { m.FirstName, m.LastName })
            .FirstOrDefaultAsync(ct);
        var nombre = nuevo is not null ? $"{nuevo.FirstName} {nuevo.LastName}" : newMemberId;

        // La linea de inscripcion sale del nodo VIGENTE del patrocinador.
        var cadena = new List<(string MemberId, int Rango)>();
        IReadOnlyDictionary<string, bool> calificados = new Dictionary<string, bool>();
        if (tipos.Any(t => t.CommissionCategoryId is CategoriaBuilder or CategoriaBuilderTurbo))
        {
            var ids = new List<string> { sponsorMemberId };
            ids.AddRange(CaminosVigentes.Ascendientes(await CaminosVigentes.DeAsync(db, sponsorMemberId, ct)));
            var rangos = await RangosDePorVidaAsync(db, ids, ct);
            cadena = ids.Select(id => (id, rangos.GetValueOrDefault(id, 0))).ToList();
            calificados = await calificacion.AreQualifiedAsync(ids, ct);
        }

        var pagos = Calcular(sponsorMemberId, nivel, totalPedido, tipos, cadena, calificados,
            (tipo, beneficiario) => existentes.Contains((tipo, beneficiario)), promo);

        var creadas = pagos.Select(p => Asiento(p, newMemberId, orderId, orderNo, nombre, ahora, createdBy)).ToList();
        if (creadas.Count > 0) await db.CommissionEarnings.AddRangeAsync(creadas, ct);

        var memberBonus = tipos.Where(t => t.CommissionCategoryId == CategoriaMemberBonus).OrderBy(t => t.Id).FirstOrDefault();
        var yaRegistrado = memberBonus is not null && existentes.Contains((memberBonus.Id, sponsorMemberId));
        return new Resultado(creadas, null, false, yaRegistrado);
    }
}
