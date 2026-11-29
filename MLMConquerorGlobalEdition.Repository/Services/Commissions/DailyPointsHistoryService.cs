using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Lo que las pantallas leen de la foto diaria de puntos (<see cref="DailyPointsSnapshot"/>): los dias de un
/// ambassador para el Daily Residual, y los puntos de cada nodo de los arboles en un dia pasado. Lo mismo para el
/// BizCenter y el admin.
/// </summary>
public interface IDailyPointsHistoryService
{
    /// <summary>
    /// La fila de ahora (en vivo, con la misma calificacion que usa el residual) y las fotos de los ultimos
    /// <see cref="DailyPointsSnapshotWriter.DiasQueSeGuardan"/> dias, de la mas nueva a la mas vieja.
    /// </summary>
    Task<DailyPointsHistoryView> GetHistoryAsync(string memberId, CancellationToken ct = default);

    /// <summary>Los dias con foto del miembro, del mas nuevo al mas viejo (para el selector de dia de los arboles).</summary>
    Task<List<DateTime>> GetDaysAsync(string memberId, CancellationToken ct = default);

    /// <summary>Pone en el nodo binario los puntos y el estado de cada miembro en <paramref name="day"/>.</summary>
    Task ApplyToDualTreeAsync(DualTreeNodeView view, DateTime day, CancellationToken ct = default);

    /// <summary>Las piernas del miembro en <paramref name="day"/>; null si no tiene foto ese dia.</summary>
    Task<(int Left, int Right)?> GetLegsAsync(string memberId, DateTime day, CancellationToken ct = default);

    /// <summary>
    /// Las piernas del miembro en <paramref name="day"/> con el tope por pierna del rango que perseguia ESE dia
    /// (<c>PursuedRankId</c> de la foto), no el de hoy. Sin foto ese dia: piernas en 0 y sin tope. Lo usan el BizCenter
    /// y el admin, asi los dos muestran lo mismo.
    /// </summary>
    Task<PiernasDelDia> GetLegsWithCapAsync(string memberId, DateTime day, CancellationToken ct = default);

    /// <summary>Pone en los hijos del visualizador de inscripcion sus puntos y su estado en <paramref name="day"/>.</summary>
    Task ApplyToVisualizerAsync(IReadOnlyList<EnrollmentVisualizerChildView> children, DateTime day, CancellationToken ct = default);
}

/// <summary>Piernas de un dia pasado y el tope por pierna (0 = no aplica) del rango que se perseguia ese dia.</summary>
public sealed record PiernasDelDia(int Left, int Right, int NextRankLegCap, string? NextRankName);

public sealed class DailyPointsHistoryView
{
    public string               MemberId { get; set; } = string.Empty;
    public DailyPointsRowView?  Now      { get; set; }
    public List<DailyPointsRowView> Days { get; set; } = new();
}

public sealed class DailyPointsRowView
{
    public DateTime Date                         { get; set; }
    /// <summary>True en la fila de ahora: calculada en vivo, todavia sin corte.</summary>
    public bool     IsLive                       { get; set; }
    public string   AccountStatus                { get; set; } = string.Empty;
    public bool     HasActiveMembership          { get; set; }
    public bool     MeetsGate                    { get; set; }
    public int      PersonalPoints               { get; set; }
    public int      PersonalCustomerPoints       { get; set; }
    public int      LeftLegPoints                { get; set; }
    public int      RightLegPoints               { get; set; }
    public int      EnrollmentPoints             { get; set; }
    public string?  QualifiedRankName            { get; set; }
    public int      EligibleDualTeamPoints       { get; set; }
    public int      EligibleEnrollmentTeamPoints { get; set; }
    /// <summary>Lo que gano de residual ese dia; null en la fila de ahora (aun no se calcula).</summary>
    public decimal? ResidualAmount               { get; set; }
}

/// <inheritdoc />
public sealed class DailyPointsHistoryService : IDailyPointsHistoryService
{
    private readonly AppDbContext              _db;
    private readonly IRankQualificationService _qualification;
    private readonly IDateTimeProvider         _clock;

    public DailyPointsHistoryService(AppDbContext db, IRankQualificationService qualification, IDateTimeProvider clock)
    {
        _db            = db;
        _qualification = qualification;
        _clock         = clock;
    }

    public async Task<DailyPointsHistoryView> GetHistoryAsync(string memberId, CancellationToken ct = default)
    {
        var desde = DailyPointsSnapshotWriter.PrimerDiaConservado(_clock.Now);
        var rangos = await RangoActual.RangosAsync(_db, ct);

        var fotos = await _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => s.MemberId == memberId && s.SnapshotDate >= desde)
            .OrderByDescending(s => s.SnapshotDate)
            .ToListAsync(ct);

        // El nombre de cada rango de la foto, aunque hoy ya no este activo o haya cambiado su requisito.
        var ids = fotos.Where(f => f.QualifiedRankId is not null).Select(f => f.QualifiedRankId!.Value).Distinct().ToList();
        var nombres = await _db.RankDefinitions.AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Name, ct);

        return new DailyPointsHistoryView
        {
            MemberId = memberId,
            Now      = await EnVivoAsync(memberId, rangos, ct),
            Days     = fotos.Select(f => new DailyPointsRowView
            {
                Date                         = f.SnapshotDate,
                AccountStatus                = f.AccountStatus.ToString(),
                HasActiveMembership          = f.MembershipLevelId is not null,
                MeetsGate                    = f.MeetsGate,
                PersonalPoints               = f.PersonalPoints,
                PersonalCustomerPoints       = f.PersonalCustomerPoints,
                LeftLegPoints                = f.LeftLegPoints,
                RightLegPoints               = f.RightLegPoints,
                EnrollmentPoints             = f.EnrollmentPoints,
                QualifiedRankName            = f.QualifiedRankId is int id ? nombres.GetValueOrDefault(id) : null,
                EligibleDualTeamPoints       = f.EligibleDualTeamPoints,
                EligibleEnrollmentTeamPoints = f.EligibleEnrollmentTeamPoints,
                ResidualAmount               = f.ResidualAmount
            }).ToList()
        };
    }

    /// <summary>Los mismos numeros que tomaria el residual si corriera ahora.</summary>
    private async Task<DailyPointsRowView?> EnVivoAsync(string memberId, List<RangoEvaluable> rangos, CancellationToken ct)
    {
        var perfil = await _db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == memberId)
            .Select(m => new { m.MemberType, m.Status })
            .FirstOrDefaultAsync(ct);
        if (perfil is null) return null;

        var entrada = await _qualification.GetQualificationInputsAsync(memberId, ct);
        var enrollment = await _db.MemberStatistics.AsNoTracking()
            .Where(s => s.MemberId == memberId).Select(s => s.EnrollmentPoints).FirstOrDefaultAsync(ct);
        var activa = await _db.MembershipSubscriptions.AsNoTracking()
            .AnyAsync(s => s.MemberId == memberId && !s.IsDeleted && s.SubscriptionStatus == MembershipStatus.Active, ct);
        var actual = perfil.MemberType == MemberType.Ambassador ? RangoActual.Evaluar(entrada, rangos) : null;

        return new DailyPointsRowView
        {
            Date                         = _clock.Now,
            IsLive                       = true,
            AccountStatus                = perfil.Status.ToString(),
            HasActiveMembership          = activa,
            MeetsGate                    = entrada.MeetsGate,
            PersonalPoints               = entrada.PersonalPoints,
            PersonalCustomerPoints       = entrada.PersonalCustomerPoints,
            LeftLegPoints                = entrada.LeftLegPoints,
            RightLegPoints               = entrada.RightLegPoints,
            EnrollmentPoints             = enrollment,
            QualifiedRankName            = actual?.Rango.Name,
            EligibleDualTeamPoints       = actual?.Resultado.EligibleDualTeamPoints ?? 0,
            EligibleEnrollmentTeamPoints = actual?.Resultado.EligibleEnrollmentTeamPoints ?? 0,
            ResidualAmount               = null
        };
    }

    public Task<List<DateTime>> GetDaysAsync(string memberId, CancellationToken ct = default)
    {
        var desde = DailyPointsSnapshotWriter.PrimerDiaConservado(_clock.Now);
        return _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => s.MemberId == memberId && s.SnapshotDate >= desde)
            .OrderByDescending(s => s.SnapshotDate)
            .Select(s => s.SnapshotDate)
            .ToListAsync(ct);
    }

    public async Task ApplyToDualTreeAsync(DualTreeNodeView view, DateTime day, CancellationToken ct = default)
    {
        var ids = new List<string> { view.MemberId };
        foreach (var c in new[] { view.LeftChild, view.RightChild })
        {
            if (c is null) continue;
            ids.Add(c.MemberId);
            if (c.LeftChild is not null) ids.Add(c.LeftChild.MemberId);
            if (c.RightChild is not null) ids.Add(c.RightChild.MemberId);
        }
        var fotos = await DelDiaAsync(ids, day, ct);

        // Quien no tiene foto ese dia todavia no estaba en el arbol: sin puntos.
        void Poner(string id, Action<int, int, string> asignar)
        {
            if (fotos.TryGetValue(id, out var f))
                asignar(f.LeftLegPoints + f.RightLegPoints, f.PersonalPoints, EstadoBinario(f));
            else
                asignar(0, 0, "unqualified");
        }

        Poner(view.MemberId, (p, pp, e) => { view.Points = p; view.PersonalPoints = pp; view.StatusCode = e; });
        foreach (var c in new[] { view.LeftChild, view.RightChild })
        {
            if (c is null) continue;
            Poner(c.MemberId, (p, pp, e) => { c.Points = p; c.PersonalPoints = pp; c.StatusCode = e; });
            foreach (var g in new[] { c.LeftChild, c.RightChild })
                if (g is not null)
                    Poner(g.MemberId, (p, pp, e) => { g.Points = p; g.PersonalPoints = pp; g.StatusCode = e; });
        }
    }

    public async Task<(int Left, int Right)?> GetLegsAsync(string memberId, DateTime day, CancellationToken ct = default)
    {
        var d = day.Date;
        var f = await _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => s.MemberId == memberId && s.SnapshotDate == d)
            .Select(s => new { s.LeftLegPoints, s.RightLegPoints })
            .FirstOrDefaultAsync(ct);
        return f is null ? null : (f.LeftLegPoints, f.RightLegPoints);
    }

    public async Task<PiernasDelDia> GetLegsWithCapAsync(string memberId, DateTime day, CancellationToken ct = default)
    {
        var d = day.Date;
        var f = await _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => s.MemberId == memberId && s.SnapshotDate == d)
            .Select(s => new { s.LeftLegPoints, s.RightLegPoints, s.PursuedRankId })
            .FirstOrDefaultAsync(ct);
        if (f is null) return new PiernasDelDia(0, 0, 0, null);
        if (f.PursuedRankId is not int rangoId) return new PiernasDelDia(f.LeftLegPoints, f.RightLegPoints, 0, null);

        // El tope con el requisito del rango que perseguia (la misma cuenta que la calificacion: RankCaps).
        var rango = await _db.RankDefinitions.AsNoTracking()
            .Where(r => r.Id == rangoId)
            .Select(r => new { r.Name, Req = r.Requirements.OrderBy(q => q.LevelNo).FirstOrDefault() })
            .FirstOrDefaultAsync(ct);
        var tope = rango?.Req is { } req ? RankCaps.DualTeamLegCap(req) : 0;
        return new PiernasDelDia(f.LeftLegPoints, f.RightLegPoints, tope, tope > 0 ? rango!.Name : null);
    }

    public async Task ApplyToVisualizerAsync(
        IReadOnlyList<EnrollmentVisualizerChildView> children, DateTime day, CancellationToken ct = default)
    {
        var fotos = await DelDiaAsync(children.Select(c => c.MemberId).ToList(), day, ct);
        foreach (var c in children)
        {
            if (fotos.TryGetValue(c.MemberId, out var f))
            {
                c.Points     = f.EnrollmentPoints;
                c.StatusCode = f.AccountStatus switch
                {
                    MemberAccountStatus.Active => "Q",
                    MemberAccountStatus.Inactive or MemberAccountStatus.Suspended => "U",
                    _ => "C"
                };
            }
            else
            {
                c.Points = 0;
            }
        }
    }

    private async Task<Dictionary<string, DailyPointsSnapshot>> DelDiaAsync(List<string> ids, DateTime day, CancellationToken ct)
    {
        var d = day.Date;
        return await _db.DailyPointsSnapshots.AsNoTracking()
            .Where(s => ids.Contains(s.MemberId) && s.SnapshotDate == d)
            .ToDictionaryAsync(s => s.MemberId, StringComparer.Ordinal, ct);
    }

    /// <summary>El mismo codigo de estado que <see cref="DualTreeNodeService"/>, con los datos del dia.</summary>
    private static string EstadoBinario(DailyPointsSnapshot f) => f.AccountStatus switch
    {
        MemberAccountStatus.Active    => f.MembershipLevelId is not null ? "qualified" : "unqualified",
        MemberAccountStatus.Inactive  => "inactive",
        MemberAccountStatus.Suspended => "suspended",
        _                             => "cancelled"
    };
}
