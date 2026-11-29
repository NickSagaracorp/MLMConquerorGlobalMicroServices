using Hangfire;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.SignupAPI.Jobs;

/// <summary>
/// HangFire recurring job — every 10 minutes.
/// Scans the SIGNUP orders (PedidosDeAlta: never renewals) completed within the lookback window and backfills
/// any missing sponsor bonus earnings with the single rule of BonoDePatrocinio, shared with SponsorBonusService
/// (signup) and the engine's manual route (promos anchored on the order date, current genealogy node):
///
///   Cat 1 — Member Bonus paid once to the direct sponsor only.
///   Cat 6 / 7 — each upline in the enrollment tree earns (their tier amount)
///                minus (the highest tier already committed below them in the chain).
///                Total paid across the chain equals the highest-ranked member's
///                full tier.  Members whose rank is lower than someone below them
///                receive nothing.
/// </summary>
[Queue("signups")]
[DisableConcurrentExecution(timeoutInSeconds: 600)]
public class BuilderBonusSweepJob
{
    private const int LookbackDays = 7;
    private static readonly int[] EligibleLevelIds = [2, 3, 4]; // VIP=2, Elite=3, Turbo=4

    private readonly AppDbContext                   _db;
    private readonly IDateTimeProvider              _dateTime;
    private readonly ILogger<BuilderBonusSweepJob> _logger;
    private readonly MLMConquerorGlobalEdition.Repository.Services.Teams.IQualificationService _qualification;

    public BuilderBonusSweepJob(
        AppDbContext db,
        IDateTimeProvider dateTime,
        ILogger<BuilderBonusSweepJob> logger,
        MLMConquerorGlobalEdition.Repository.Services.Teams.IQualificationService qualification)
    {
        _db            = db;
        _dateTime      = dateTime;
        _logger        = logger;
        _qualification = qualification;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var now   = _dateTime.Now;
        var since = now.AddDays(-LookbackDays);

        // La regla vive en BonoDePatrocinio (la misma del alta y de la ruta manual del motor).
        var allTypes = await BonoDePatrocinio.Tipos(_db).ToListAsync(ct);

        if (allTypes.Count == 0)
        {
            _logger.LogWarning("Builder Bonus sweep: no active sponsor bonus types — skipping.");
            return;
        }

        // ── Step 1: Pedidos de ALTA de la ventana (criterio explicito: PedidosDeAlta), con su nivel ──
        // Antes tomaba cualquier pedido Completed y suponia que las renovaciones nunca quedan en Completed.
        var windowOrders = _db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatus.Completed && o.CreationDate >= since)
            .SoloDeAlta(_db);
        var orderLevels = await _db.GetHighestMembershipLevelIdsAsync(
            windowOrders.Select(o => o.Id), EligibleLevelIds, ct);

        if (orderLevels.Count == 0) return;

        // ── Step 2: Pedidos de alta con patrocinador ─────────────────────────
        var candidates = await (
            from o  in windowOrders
            join mp in _db.MemberProfiles.AsNoTracking() on o.MemberId equals mp.MemberId
            where mp.SponsorMemberId != null
            select new
            {
                OrderId         = o.Id,
                OrderNo         = o.OrderNo ?? o.Id,
                NewMemberId     = o.MemberId,
                SponsorMemberId = mp.SponsorMemberId!,
                OrderTotal      = o.TotalAmount,
                o.OrderDate
            }
        ).ToListAsync(ct);
        candidates = candidates.Where(c => orderLevels.ContainsKey(c.OrderId)).ToList();

        if (candidates.Count == 0) return;

        // ── Step 3: New member full names ────────────────────────────────────
        var newMemberIds = candidates.Select(c => c.NewMemberId).Distinct().ToList();
        var memberNames = await _db.MemberProfiles.AsNoTracking()
            .Where(m => newMemberIds.Contains(m.MemberId))
            .Select(m => new { m.MemberId, m.FirstName, m.LastName })
            .ToDictionaryAsync(m => m.MemberId, m => $"{m.FirstName} {m.LastName}", ct);

        // ── Step 4: Linea de cada patrocinador desde su nodo VIGENTE ─────────
        // Antes un ToDictionary por MemberId sobre todas las filas: con dos nodos vivos fallaba el barrido entero.
        var sponsorIds     = candidates.Select(c => c.SponsorMemberId).Distinct().ToList();
        var genealogyPaths = await CaminosVigentes.DeAsync(_db, sponsorIds, ct);

        var allChainMemberIds = new HashSet<string>(sponsorIds);
        var sponsorAncestors  = new Dictionary<string, List<string>>(); // sponsorId → [closest, …, root]
        foreach (var (sponsorId, path) in genealogyPaths)
        {
            var ancestors = CaminosVigentes.Ascendientes(path);
            sponsorAncestors[sponsorId] = ancestors;
            foreach (var a in ancestors) allChainMemberIds.Add(a);
        }

        // ── Step 5: Rangos de por vida y calificados de toda la linea (lote) ──
        var allChainMemberIdsList = allChainMemberIds.ToList();
        var allChainRanks  = await BonoDePatrocinio.RangosDePorVidaAsync(_db, allChainMemberIdsList, ct);
        var qualifiedChain = await _qualification.AreQualifiedAsync(allChainMemberIdsList, ct);

        // ── Step 5b: Promociones, ancladas en la fecha de cada pedido (misma regla que el alta) ──
        var promos = await BonoDePatrocinio.PromosAsync(
            _db, candidates.Select(c => (c.OrderId, c.OrderDate == default ? now : c.OrderDate)).ToList(), ct);

        // ── Step 6: Existing sponsor bonus earnings for all orders ───────────
        var orderIds       = candidates.Select(c => c.OrderId).Distinct().ToList();
        var sponsorTypeIds = allTypes.Select(t => t.Id).ToList();

        var existingEarnings = await _db.CommissionEarnings.AsNoTracking()
            // Por pedido y tipo basta (indice unico SourceOrderId+CommissionTypeId); sin el IN de toda la cadena.
            .Where(e => e.BeneficiaryMemberId != null
                     && orderIds.Contains(e.SourceOrderId!)
                     && sponsorTypeIds.Contains(e.CommissionTypeId))
            .Select(e => new { e.SourceOrderId, e.CommissionTypeId, e.BeneficiaryMemberId })
            .ToListAsync(ct);

        // Key: "orderId|typeId|memberId" — salta lo ya pagado (cancelado incluido) y evita repetir en la corrida.
        var existingSet = existingEarnings
            .Where(e => e.SourceOrderId != null && e.BeneficiaryMemberId != null)
            .Select(e => EarningKey(e.SourceOrderId!, e.CommissionTypeId, e.BeneficiaryMemberId!))
            .ToHashSet();

        var actor   = $"builder-bonus-sweep · {now:yyyy-MM-dd HH:mm}";
        int awarded = 0;

        foreach (var candidate in candidates)
        {
            if (!orderLevels.TryGetValue(candidate.OrderId, out var membershipLevelId))
                continue;

            try
            {
                var memberFullName = memberNames.GetValueOrDefault(candidate.NewMemberId, candidate.NewMemberId);

                var chain = new List<(string MemberId, int Rango)>
                {
                    (candidate.SponsorMemberId, allChainRanks.GetValueOrDefault(candidate.SponsorMemberId, 0))
                };
                foreach (var ancestorId in sponsorAncestors.GetValueOrDefault(candidate.SponsorMemberId, []))
                    chain.Add((ancestorId, allChainRanks.GetValueOrDefault(ancestorId, 0)));

                var pagos = BonoDePatrocinio.Calcular(
                    candidate.SponsorMemberId, membershipLevelId, candidate.OrderTotal, allTypes, chain, qualifiedChain,
                    (tipo, beneficiario) => existingSet.Contains(EarningKey(candidate.OrderId, tipo, beneficiario)),
                    promos.GetValueOrDefault(candidate.OrderId));

                foreach (var pago in pagos)
                {
                    _db.CommissionEarnings.Add(BonoDePatrocinio.Asiento(
                        pago, candidate.NewMemberId, candidate.OrderId, candidate.OrderNo, memberFullName, now, actor));
                    existingSet.Add(EarningKey(candidate.OrderId, pago.Tipo.Id, pago.BeneficiaryMemberId));
                    _logger.LogInformation(
                        "Builder Bonus sweep: awarded Cat{Cat} (type {TypeId}) ${Amount}{Promo} to {Member} for order {Order}",
                        pago.Tipo.CommissionCategoryId, pago.Tipo.Id, pago.Monto,
                        pago.NotaPromo is null ? string.Empty : $" ({pago.NotaPromo})",
                        pago.BeneficiaryMemberId, candidate.OrderId);
                }

                if (pagos.Count > 0)
                {
                    await _db.SaveChangesAsync(ct);
                    awarded += pagos.Count;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Builder Bonus sweep: error processing order {OrderId}", candidate.OrderId);
                _db.ChangeTracker.Clear();
            }
        }

        _logger.LogInformation("Builder Bonus sweep complete — {Count} commissions awarded.", awarded);
    }

    private static string EarningKey(string orderId, int typeId, string memberId)
        => $"{orderId}|{typeId}|{memberId}";
}
