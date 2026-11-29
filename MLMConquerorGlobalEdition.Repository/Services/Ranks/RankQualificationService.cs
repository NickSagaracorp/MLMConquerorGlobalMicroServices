using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <inheritdoc />
public sealed class RankQualificationService : IRankQualificationService
{
    private readonly AppDbContext _db;
    private readonly IEnrollmentTeamPointsService _enrollment;
    private readonly IPersonalCustomerPointsService _personal;

    public RankQualificationService(
        AppDbContext db,
        IEnrollmentTeamPointsService enrollment,
        IPersonalCustomerPointsService personal)
    {
        _db = db;
        _enrollment = enrollment;
        _personal = personal;
    }

    public async Task<bool> MeetsUniversalGateAsync(string memberId, CancellationToken ct = default)
        => (await EvaluateGateAsync(memberId, ct)).MeetsGate;

    public async Task<RankQualificationResult> QualifiesForRankAsync(
        string memberId, RankRequirement requirement, CancellationToken ct = default)
    {
        var snapshot = await LoadMemberSnapshotAsync(memberId, ct);
        return Evaluate(snapshot, requirement);
    }

    public Task<RankQualificationInputs> GetQualificationInputsAsync(string memberId, CancellationToken ct = default)
        => LoadMemberSnapshotAsync(memberId, ct);

    public async Task<IReadOnlyList<(RankRequirement Requirement, RankQualificationResult Result)>>
        QualifiesForAllRanksAsync(
            string memberId,
            IReadOnlyList<RankRequirement> requirements,
            CancellationToken ct = default)
    {
        if (requirements is null || requirements.Count == 0)
            return Array.Empty<(RankRequirement, RankQualificationResult)>();

        // Load the per-member qualification inputs ONCE, then evaluate each requirement
        // against the same in-memory snapshot. This collapses what was previously N
        // round-trips (gate + dual-team + enrollment + statistics + external + orders per
        // requirement) into a single batched load.
        var snapshot = await LoadMemberSnapshotAsync(memberId, ct);

        var results = new (RankRequirement, RankQualificationResult)[requirements.Count];
        for (var i = 0; i < requirements.Count; i++)
            results[i] = (requirements[i], Evaluate(snapshot, requirements[i]));

        return results;
    }

    /// <summary>Miembros por consulta en la carga en bloque: acota los parametros y la memoria de cada viaje.</summary>
    private const int BulkChunkSize = 2_000;

    public async Task<IReadOnlyDictionary<string, RankQualificationInputs>> GetQualificationInputsForManyAsync(
        IReadOnlyCollection<string> memberIds, CancellationToken ct = default)
    {
        var result = new Dictionary<string, RankQualificationInputs>(StringComparer.Ordinal);
        var ids = memberIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return result;

        var (minSponsored, minPpWith, minPpWithout) = await ReadGateConfigAsync(ct);

        // Para casi toda la red (el residual diario) los IN por trozos son lentos: 1,88 ms por miembro
        // con el millon. Ahi conviene leer cada tabla una vez de corrido y filtrar en memoria.
        if (ids.Count >= FullScanThreshold)
            return await LoadAllAsync(ids, minSponsored, minPpWith, minPpWithout, ct);

        foreach (var chunk in ids.Chunk(BulkChunkSize))
        {
            // Patrocinados directos: cuenta (puerta), externos (eje ExternalMembers) y los ids para la PCP.
            var sponsored = await _db.MemberProfiles.AsNoTracking()
                .Where(m => m.SponsorMemberId != null && chunk.Contains(m.SponsorMemberId))
                .Select(m => new { Sponsor = m.SponsorMemberId!, m.MemberId, m.MemberType })
                .ToListAsync(ct);
            var sponsoredBy = sponsored.ToLookup(x => x.Sponsor, StringComparer.Ordinal);

            // PCP = puntos de la membresia activa propia + la de cada patrocinado directo. Mismo calculo que
            // PersonalCustomerPointsService: pedidos distintos de las suscripciones Active, sumando QualificationPoins.
            var pcpMembers = chunk.Concat(sponsored.Select(x => x.MemberId)).Distinct(StringComparer.Ordinal).ToList();
            var activeOrders = new List<(string MemberId, string OrderId)>();
            foreach (var part in pcpMembers.Chunk(BulkChunkSize))
                activeOrders.AddRange((await _db.MembershipSubscriptions.AsNoTracking()
                        .Where(s => part.Contains(s.MemberId) && s.SubscriptionStatus == MembershipStatus.Active && s.LastOrderId != null)
                        .Select(s => new { s.MemberId, OrderId = s.LastOrderId! })
                        .ToListAsync(ct))
                    .Select(x => (x.MemberId, x.OrderId)));
            var orderPoints = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var part in activeOrders.Select(o => o.OrderId).Distinct(StringComparer.Ordinal).Chunk(BulkChunkSize))
                foreach (var row in await (
                        from od in _db.OrderDetails.AsNoTracking()
                        join p in _db.Products.AsNoTracking() on od.ProductId equals p.Id
                        where part.Contains(od.OrderId)
                        group p.QualificationPoins by od.OrderId into g
                        select new { OrderId = g.Key, Points = g.Sum() }).ToListAsync(ct))
                    orderPoints[row.OrderId] = row.Points;
            var ordersByMember = activeOrders.ToLookup(o => o.MemberId, o => o.OrderId, StringComparer.Ordinal);

            var duals = (await _db.DualTeamTree.AsNoTracking()
                    .Where(d => chunk.Contains(d.MemberId) && !d.IsDeleted)
                    .Select(d => new { d.MemberId, d.LeftLegPoints, d.RightLegPoints })
                    .ToListAsync(ct))
                .GroupBy(d => d.MemberId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            // Ramas del Enrollment Team: cada hijo directo en GenealogyTree con sus EnrollmentPoints (0 sin
            // estadistica), como EnrollmentTeamPointsService.GetEnrollmentBranchPointsAsync.
            var children = await _db.GenealogyTree.AsNoTracking()
                .Where(g => g.ParentMemberId != null && chunk.Contains(g.ParentMemberId) && !g.IsDeleted)
                .Select(g => new { Parent = g.ParentMemberId!, g.MemberId })
                .ToListAsync(ct);
            var statIds = chunk.Concat(children.Select(c => c.MemberId)).Distinct(StringComparer.Ordinal).ToList();
            var stats = new Dictionary<string, (int EnrollmentPoints, int PersonalPoints)>(StringComparer.Ordinal);
            foreach (var part in statIds.Chunk(BulkChunkSize))
                foreach (var st in await _db.MemberStatistics.AsNoTracking()
                        .Where(s => part.Contains(s.MemberId))
                        .Select(s => new { s.MemberId, s.EnrollmentPoints, s.PersonalPoints })
                        .ToListAsync(ct))
                    stats.TryAdd(st.MemberId, (st.EnrollmentPoints, st.PersonalPoints));
            var branchesByParent = children.ToLookup(c => c.Parent, StringComparer.Ordinal);

            var sales = await _db.Orders.AsNoTracking()
                .Where(o => chunk.Contains(o.MemberId) && o.Status == OrderStatus.Completed)
                .GroupBy(o => o.MemberId)
                .Select(g => new { MemberId = g.Key, Total = g.Sum(o => o.TotalAmount) })
                .ToDictionaryAsync(x => x.MemberId, x => x.Total, ct);

            foreach (var memberId in chunk)
            {
                var own = sponsoredBy[memberId].ToList();
                var pcp = ordersByMember[memberId]
                    .Concat(own.SelectMany(x => ordersByMember[x.MemberId]))
                    .Distinct(StringComparer.Ordinal)
                    .Sum(o => orderPoints.GetValueOrDefault(o));
                var sponsoredCount = own.Count;
                var meetsGate = (sponsoredCount >= minSponsored && pcp >= minPpWith) || pcp >= minPpWithout;
                duals.TryGetValue(memberId, out var dual);

                result[memberId] = new RankQualificationInputs(
                    meetsGate,
                    pcp,
                    sponsoredCount,
                    minSponsored,
                    minPpWith,
                    minPpWithout,
                    (int)(dual?.LeftLegPoints ?? 0),
                    (int)(dual?.RightLegPoints ?? 0),
                    branchesByParent[memberId]
                        .Select(c => new EnrollmentBranchPoints(c.MemberId, stats.TryGetValue(c.MemberId, out var cs) ? cs.EnrollmentPoints : 0))
                        .ToList(),
                    stats.TryGetValue(memberId, out var ms) ? ms.PersonalPoints : 0,
                    own.Count(x => x.MemberType == MemberType.ExternalMember),
                    sales.GetValueOrDefault(memberId));
            }
        }

        return result;
    }

    /// <summary>
    /// Desde cuantos miembros la carga en bloque lee las tablas completas en lugar de ir por trozos.
    /// Publico para que las pruebas recorran los dos caminos.
    /// </summary>
    public int FullScanThreshold { get; init; } = 20_000;

    /// <summary>
    /// La misma foto que la carga por trozos, leyendo cada tabla una sola vez en streaming. Pensado para
    /// los jobs que evaluan casi a todos: el costo es lineal en el tamano de la red, no en viajes a la base.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, RankQualificationInputs>> LoadAllAsync(
        List<string> ids, int minSponsored, int minPpWith, int minPpWithout, CancellationToken ct)
    {
        var wanted = new HashSet<string>(ids, StringComparer.Ordinal);

        // Puntos de calificacion de cada pedido (suma de QualificationPoins de sus productos).
        var orderPoints = new Dictionary<string, int>(StringComparer.Ordinal);
        await foreach (var row in (
                from od in _db.OrderDetails.AsNoTracking()
                join p in _db.Products.AsNoTracking() on od.ProductId equals p.Id
                group p.QualificationPoins by od.OrderId into g
                select new { OrderId = g.Key, Points = g.Sum() }).AsAsyncEnumerable().WithCancellation(ct))
            orderPoints[row.OrderId] = row.Points;

        // Pedidos de las membresias activas de cada miembro (casi siempre uno).
        var activeOrders = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await foreach (var sub in _db.MembershipSubscriptions.AsNoTracking()
                .Where(s => s.SubscriptionStatus == MembershipStatus.Active && s.LastOrderId != null)
                .Select(s => new { s.MemberId, OrderId = s.LastOrderId! })
                .AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!activeOrders.TryGetValue(sub.MemberId, out var list)) activeOrders[sub.MemberId] = list = new List<string>(1);
            list.Add(sub.OrderId);
        }

        // Patrocinados directos de los pedidos: cuenta, externos y los pedidos que entran a la PCP
        // (pedidos distintos, como PersonalCustomerPointsService).
        var sponsoredCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var externalCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var pcpOrders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> OrdersOf(string memberId)
        {
            if (!pcpOrders.TryGetValue(memberId, out var set)) pcpOrders[memberId] = set = new HashSet<string>(StringComparer.Ordinal);
            return set;
        }
        foreach (var id in ids)
            if (activeOrders.TryGetValue(id, out var own)) OrdersOf(id).UnionWith(own);
        await foreach (var m in _db.MemberProfiles.AsNoTracking()
                .Where(m => m.SponsorMemberId != null)
                .Select(m => new { Sponsor = m.SponsorMemberId!, m.MemberId, m.MemberType })
                .AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!wanted.Contains(m.Sponsor)) continue;
            sponsoredCount[m.Sponsor] = sponsoredCount.GetValueOrDefault(m.Sponsor) + 1;
            if (m.MemberType == MemberType.ExternalMember)
                externalCount[m.Sponsor] = externalCount.GetValueOrDefault(m.Sponsor) + 1;
            if (activeOrders.TryGetValue(m.MemberId, out var theirs)) OrdersOf(m.Sponsor).UnionWith(theirs);
        }
        activeOrders.Clear();

        var duals = new Dictionary<string, (int Left, int Right)>(StringComparer.Ordinal);
        await foreach (var d in _db.DualTeamTree.AsNoTracking().Where(d => !d.IsDeleted)
                .Select(d => new { d.MemberId, d.LeftLegPoints, d.RightLegPoints })
                .AsAsyncEnumerable().WithCancellation(ct))
            if (wanted.Contains(d.MemberId)) duals.TryAdd(d.MemberId, ((int)d.LeftLegPoints, (int)d.RightLegPoints));

        // Estadisticas de todos: los hijos de una rama pueden ser cualquier miembro.
        var stats = new Dictionary<string, (int EnrollmentPoints, int PersonalPoints)>(StringComparer.Ordinal);
        await foreach (var st in _db.MemberStatistics.AsNoTracking()
                .Select(s => new { s.MemberId, s.EnrollmentPoints, s.PersonalPoints })
                .AsAsyncEnumerable().WithCancellation(ct))
            stats.TryAdd(st.MemberId, (st.EnrollmentPoints, st.PersonalPoints));

        var branches = new Dictionary<string, List<EnrollmentBranchPoints>>(StringComparer.Ordinal);
        await foreach (var g in _db.GenealogyTree.AsNoTracking()
                .Where(g => g.ParentMemberId != null && !g.IsDeleted)
                .Select(g => new { Parent = g.ParentMemberId!, g.MemberId })
                .AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!wanted.Contains(g.Parent)) continue;
            if (!branches.TryGetValue(g.Parent, out var list)) branches[g.Parent] = list = new List<EnrollmentBranchPoints>();
            list.Add(new EnrollmentBranchPoints(g.MemberId, stats.TryGetValue(g.MemberId, out var cs) ? cs.EnrollmentPoints : 0));
        }

        var sales = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await foreach (var o in _db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Completed)
                .GroupBy(o => o.MemberId)
                .Select(g => new { MemberId = g.Key, Total = g.Sum(o => o.TotalAmount) })
                .AsAsyncEnumerable().WithCancellation(ct))
            if (wanted.Contains(o.MemberId)) sales[o.MemberId] = o.Total;

        var result = new Dictionary<string, RankQualificationInputs>(ids.Count, StringComparer.Ordinal);
        foreach (var memberId in ids)
        {
            var pcp = pcpOrders.TryGetValue(memberId, out var orders) ? orders.Sum(o => orderPoints.GetValueOrDefault(o)) : 0;
            var count = sponsoredCount.GetValueOrDefault(memberId);
            var meetsGate = (count >= minSponsored && pcp >= minPpWith) || pcp >= minPpWithout;
            duals.TryGetValue(memberId, out var dual);

            result[memberId] = new RankQualificationInputs(
                meetsGate,
                pcp,
                count,
                minSponsored,
                minPpWith,
                minPpWithout,
                dual.Left,
                dual.Right,
                branches.TryGetValue(memberId, out var b) ? b : new List<EnrollmentBranchPoints>(),
                stats.TryGetValue(memberId, out var ms) ? ms.PersonalPoints : 0,
                externalCount.GetValueOrDefault(memberId),
                sales.GetValueOrDefault(memberId));
        }
        return result;
    }

    private async Task<RankQualificationInputs> LoadMemberSnapshotAsync(string memberId, CancellationToken ct)
    {
        var gate = await EvaluateGateAsync(memberId, ct);

        var dual = await _db.DualTeamTree.AsNoTracking()
            .FirstOrDefaultAsync(d => d.MemberId == memberId && !d.IsDeleted, ct);
        var leftLeg  = (int)(dual?.LeftLegPoints  ?? 0);
        var rightLeg = (int)(dual?.RightLegPoints ?? 0);

        var enrollmentBranches = await _enrollment.GetEnrollmentBranchPointsAsync(memberId, ct);

        var stat = await _db.MemberStatistics.AsNoTracking()
            .FirstOrDefaultAsync(s => s.MemberId == memberId, ct);
        var personalPoints = stat?.PersonalPoints ?? 0;

        var externalCount = await _db.MemberProfiles.AsNoTracking()
            .CountAsync(m => m.SponsorMemberId == memberId && m.MemberType == MemberType.ExternalMember, ct);

        var salesVolume = await _db.Orders.AsNoTracking()
            .Where(o => o.MemberId == memberId && o.Status == OrderStatus.Completed)
            .SumAsync(o => (decimal?)o.TotalAmount ?? 0, ct);

        return new RankQualificationInputs(
            gate.MeetsGate,
            gate.PersonalCustomerPoints,
            gate.SponsoredMembersCount,
            gate.MinSponsored,
            gate.MinPpWith,
            gate.MinPpWithout,
            leftLeg,
            rightLeg,
            enrollmentBranches,
            personalPoints,
            externalCount,
            salesVolume);
    }

    /// <summary>
    /// La evaluacion de un requisito sobre una foto ya cargada. Publica para quien carga las fotos
    /// en bloque (<see cref="GetQualificationInputsForManyAsync"/>) y evalua sin volver a la base.
    /// </summary>
    public static RankQualificationResult Evaluate(RankQualificationInputs s, RankRequirement requirement)
    {
        var eligibleDt = RankCaps.EligibleDualTeam(requirement, s.LeftLegPoints, s.RightLegPoints);
        var eligibleEt = RankCaps.EligibleEnrollmentTeam(requirement, s.EnrollmentBranches);

        // Threshold <= 0 opts that axis OUT.
        // SponsoredMembers is NOT a per-rank axis — it is governed solely by the universal gate.
        var meetsDt       = requirement.TeamPoints <= 0       || eligibleDt >= requirement.TeamPoints;
        var meetsEt       = requirement.EnrollmentTeam <= 0   || eligibleEt >= requirement.EnrollmentTeam;
        var meetsExternal = requirement.ExternalMembers <= 0  || s.ExternalMembersCount >= requirement.ExternalMembers;
        var meetsPersonal = requirement.PersonalPoints <= 0   || s.PersonalPoints >= requirement.PersonalPoints;
        var meetsSales    = requirement.SalesVolume <= 0      || s.SalesVolume >= requirement.SalesVolume;

        var qualifies = s.MeetsGate && meetsDt && meetsEt
                        && meetsExternal && meetsPersonal && meetsSales;

        return new RankQualificationResult
        {
            Qualifies = qualifies,
            MeetsGate = s.MeetsGate,
            MeetsDualTeam = meetsDt,
            MeetsEnrollmentTeam = meetsEt,
            MeetsExternalMembers = meetsExternal,
            MeetsPersonalPoints = meetsPersonal,
            MeetsSalesVolume = meetsSales,
            EligibleDualTeamPoints = eligibleDt,
            EligibleEnrollmentTeamPoints = eligibleEt,
            PersonalCustomerPoints = s.PersonalCustomerPoints,
            SponsoredMembersCount = s.SponsoredMembersCount,
            SalesVolume = s.SalesVolume
        };
    }

    private sealed record GateInputs(
        bool MeetsGate, int PersonalCustomerPoints, int SponsoredMembersCount,
        int MinSponsored, int MinPpWith, int MinPpWithout);

    private async Task<GateInputs> EvaluateGateAsync(string memberId, CancellationToken ct)
    {
        var (minSponsored, minPpWith, minPpWithout) = await ReadGateConfigAsync(ct);
        var pcp = await _personal.GetPersonalCustomerPointsAsync(memberId, ct);
        var sponsored = await _db.MemberProfiles.AsNoTracking()
            .CountAsync(m => m.SponsorMemberId == memberId, ct);
        var meetsGate = (sponsored >= minSponsored && pcp >= minPpWith) || pcp >= minPpWithout;
        return new GateInputs(meetsGate, pcp, sponsored, minSponsored, minPpWith, minPpWithout);
    }

    private async Task<(int MinSponsored, int MinPpWith, int MinPpWithout)> ReadGateConfigAsync(CancellationToken ct)
    {
        var rows = await _db.GlobalParameters.AsNoTracking()
            .Where(p => p.Key == RankGateParameters.MinSponsoredMembersKey
                     || p.Key == RankGateParameters.MinPersonalPointsWithSponsorsKey
                     || p.Key == RankGateParameters.MinPersonalPointsWithoutSponsorsKey)
            .ToDictionaryAsync(p => p.Key, p => p.Value, ct);

        return (
            ReadInt(rows, RankGateParameters.MinSponsoredMembersKey, RankGateParameters.DefaultMinSponsoredMembers),
            ReadInt(rows, RankGateParameters.MinPersonalPointsWithSponsorsKey, RankGateParameters.DefaultMinPersonalPointsWithSponsors),
            ReadInt(rows, RankGateParameters.MinPersonalPointsWithoutSponsorsKey, RankGateParameters.DefaultMinPersonalPointsWithoutSponsors));
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> rows, string key, int fallback)
        => rows.TryGetValue(key, out var raw) && int.TryParse(raw, out var parsed) ? parsed : fallback;
}
