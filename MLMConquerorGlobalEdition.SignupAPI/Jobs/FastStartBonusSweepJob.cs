using Hangfire;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.SignupAPI.Jobs;

/// <summary>
/// HangFire recurring job — every 5 minutes.
/// Pays FSB1/2/3 to any sponsor who has qualified but hasn't been paid yet, and repairs FSB3 window dates that
/// were never written (FSB2 earned against an old binary that lacked the date-advance code). La regla es la de
/// <see cref="FastStartReglas"/>, la misma del alta, del relleno del admin y del endpoint del motor: dos reclutas
/// Elite/Turbo inscritos en la ventana y activos a la vez (medido en ese momento, no hoy), mitad ya y mitad retenida,
/// y si la ventana 1 se gana en la extendida las ventanas 2 y 3 se pierden.
///
/// Por conjuntos: una lectura de los contadores con una ventana abierta (con el MemberId del
/// patrocinador), una de lo ya ganado, una de los reclutas que caen en alguna de sus ventanas y una de su
/// actividad; la decision se toma en memoria y solo se escribe para quien cobra.
/// </summary>
[Queue("signups")]
[DisableConcurrentExecution(timeoutInSeconds: 600)]
public class FastStartBonusSweepJob
{
    private const string Actor = "fsb-sweep";

    private readonly AppDbContext       _db;
    private readonly IDateTimeProvider  _dateTime;
    private readonly ILogger<FastStartBonusSweepJob> _logger;

    public FastStartBonusSweepJob(
        AppDbContext db,
        IDateTimeProvider dateTime,
        ILogger<FastStartBonusSweepJob> logger)
    {
        _db       = db;
        _dateTime = dateTime;
        _logger   = logger;
    }

    private sealed record Abierto(string CountdownId, string SponsorMemberId, FastStartReglas.Ventanas Ventanas);

    private sealed record ReclutaLeido(string SponsorMemberId, string MemberId, string FirstName, string LastName, DateTime EnrollDate);

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var now = _dateTime.Now;

        var typeByTrigger = await FastStartReglas.TiposAsync(_db, ct);
        if (typeByTrigger.Count == 0)
        {
            _logger.LogWarning("FSB sweep: no active FSB CommissionTypes found — skipping.");
            return;
        }

        await RepairFsb3DatesAsync(typeByTrigger, now, ct);

        // Contadores con alguna ventana abierta ahora, con el MemberId del patrocinador.
        var abiertosQuery =
            from c in _db.CommissionCountDowns.AsNoTracking()
            where (c.FastStartBonus1Start         <= now && now <= c.FastStartBonus1End)
               || (c.FastStartBonus1ExtendedStart <= now && now <= c.FastStartBonus1ExtendedEnd)
               || (c.FastStartBonus2Start         <= now && now <= c.FastStartBonus2End)
               || (c.FastStartBonus3Start         <= now && now <= c.FastStartBonus3End)
            join p in _db.MemberProfiles.AsNoTracking() on c.MemberId equals p.UserId
            select new { c, p.MemberId };

        var abiertos = (await abiertosQuery
                .Select(x => new
                {
                    x.c.Id, x.MemberId,
                    x.c.FastStartBonus1Start, x.c.FastStartBonus1End,
                    x.c.FastStartBonus1ExtendedStart, x.c.FastStartBonus1ExtendedEnd,
                    x.c.FastStartBonus2Start, x.c.FastStartBonus2End,
                    x.c.FastStartBonus3Start, x.c.FastStartBonus3End
                })
                .ToListAsync(ct))
            .DistinctBy(a => a.Id)
            .Select(a => new Abierto(a.Id, a.MemberId, new FastStartReglas.Ventanas(
                a.FastStartBonus1Start, a.FastStartBonus1End, a.FastStartBonus1ExtendedStart, a.FastStartBonus1ExtendedEnd,
                a.FastStartBonus2Start, a.FastStartBonus2End, a.FastStartBonus3Start, a.FastStartBonus3End)))
            .ToList();

        if (abiertos.Count == 0) return;

        // Lo ya ganado (no cancelado) por esos patrocinadores, con su fecha, en una sola lectura.
        var ventanaDeTipo = typeByTrigger.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        var fsbTypeIds = ventanaDeTipo.Keys.ToArray();
        var ganadas = (await (
                from e in _db.CommissionEarnings.AsNoTracking()
                where fsbTypeIds.Contains(e.CommissionTypeId) && e.Status != CommissionEarningStatus.Cancelled
                join a in abiertosQuery on e.BeneficiaryMemberId equals a.MemberId
                select new { e.BeneficiaryMemberId, e.CommissionTypeId, e.EarnedDate })
                .ToListAsync(ct))
            .GroupBy(x => x.BeneficiaryMemberId!)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => ventanaDeTipo[x.CommissionTypeId]).ToDictionary(v => v.Key, v => v.Min(x => x.EarnedDate)));

        // Reclutas con membresia Elite/Turbo (en cualquier estado: si estaban activos al calificar se mide abajo)
        // inscritos dentro de alguna ventana de su patrocinador.
        var niveles = FastStartReglas.NivelesQueCuentan;
        var conNivel = _db.MembershipSubscriptions.AsNoTracking()
            .Where(s => !s.IsDeleted && niveles.Contains(s.MembershipLevelId));
        var leidos = (await (
                from a in abiertosQuery
                join m in _db.MemberProfiles.AsNoTracking() on a.MemberId equals m.SponsorMemberId
                where (a.c.FastStartBonus1Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus1End)
                   || (a.c.FastStartBonus1ExtendedStart <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus1ExtendedEnd)
                   || (a.c.FastStartBonus2Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus2End)
                   || (a.c.FastStartBonus3Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus3End)
                where conNivel.Any(s => s.MemberId == m.MemberId)
                select new ReclutaLeido(a.MemberId, m.MemberId, m.FirstName, m.LastName, m.EnrollDate))
                .ToListAsync(ct))
            .DistinctBy(r => (r.SponsorMemberId, r.MemberId))
            .ToList();

        // Solo los patrocinadores con al menos dos candidatos necesitan la actividad de sus reclutas.
        leidos = leidos.GroupBy(r => r.SponsorMemberId).Where(g => g.Count() >= FastStartReglas.ReclutasPorVentana)
            .SelectMany(g => g).ToList();
        var actividad = await FastStartReglas.ActividadAsync(_db, leidos.Select(r => r.MemberId).ToList(), ct);
        var reclutas = leidos
            .Where(r => actividad.ContainsKey(r.MemberId))
            .Select(r => (r.SponsorMemberId, Recluta: FastStartReglas.ConActividad(
                r.MemberId, r.FirstName, r.LastName, r.EnrollDate, actividad[r.MemberId])))
            .ToLookup(x => x.SponsorMemberId, x => x.Recluta);

        int awarded = 0;

        foreach (var abierto in abiertos)
        {
            var mios = reclutas[abierto.SponsorMemberId].ToList();
            if (mios.Count < FastStartReglas.ReclutasPorVentana) continue;

            try
            {
                var earnedCount = await ProcessSponsorAsync(
                    abierto, mios, ganadas.GetValueOrDefault(abierto.SponsorMemberId) ?? new Dictionary<int, DateTime>(),
                    now, typeByTrigger, ct);
                if (_db.ChangeTracker.HasChanges())
                {
                    await _db.SaveChangesAsync(ct);
                    awarded += earnedCount;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FSB sweep: error processing sponsor {MemberId}", abierto.SponsorMemberId);
                _db.ChangeTracker.Clear();
            }
        }

        _logger.LogInformation("FSB sweep complete — {Count} commissions awarded.", awarded);
    }

    /// <summary>
    /// Contadores sin fechas de la ventana 3 cuyo patrocinador ya gano el FSB2: la ventana 3 empieza
    /// en esa fecha y dura 7 dias. Una lectura; solo se cargan para escribir los que hay que reparar.
    /// </summary>
    private async Task RepairFsb3DatesAsync(Dictionary<int, CommissionType> typeByTrigger, DateTime now, CancellationToken ct)
    {
        if (!typeByTrigger.TryGetValue(2, out var fsb2Type)) return;

        var fsb2Id = fsb2Type.Id;
        var reparar = await (
                from c in _db.CommissionCountDowns.AsNoTracking()
                where c.FastStartBonus3Start == default
                join p in _db.MemberProfiles.AsNoTracking() on c.MemberId equals p.UserId
                let ganado = _db.CommissionEarnings
                    .Where(e => e.BeneficiaryMemberId == p.MemberId
                             && e.CommissionTypeId == fsb2Id
                             && e.Status != CommissionEarningStatus.Cancelled)
                    .Min(e => (DateTime?)e.EarnedDate)
                where ganado != null
                select new { c.Id, Ganado = ganado })
            .ToListAsync(ct);

        if (reparar.Count == 0) return;

        var fechas = reparar.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().Ganado!.Value);
        var ids = fechas.Keys.ToList();
        var contadores = await _db.CommissionCountDowns.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        foreach (var c in contadores)
        {
            FastStartReglas.RepararVentana3(c, new Dictionary<int, DateTime> { [2] = fechas[c.Id] });
            c.LastUpdateDate = now;
            c.LastUpdateBy   = Actor;
        }
        await _db.SaveChangesAsync(ct);
        _db.ChangeTracker.Clear();
    }

    /// <summary>
    /// Evalua las ventanas de un patrocinador con sus reclutas ya leidos (FastStartReglas.Evaluar). Solo se lee de
    /// la base cuando hay que pagar: el pedido de origen y el contador a actualizar.
    /// </summary>
    private async Task<int> ProcessSponsorAsync(
        Abierto abierto,
        List<FastStartReglas.Recluta> reclutas,
        Dictionary<int, DateTime> ganadas,
        DateTime now,
        Dictionary<int, CommissionType> typeByTrigger,
        CancellationToken ct)
    {
        var sponsorMemberId = abierto.SponsorMemberId;
        var (pagos, quedan) = FastStartReglas.Evaluar(abierto.Ventanas, typeByTrigger, ganadas, reclutas, now);
        if (pagos.Count == 0) return 0;

        foreach (var pago in pagos)
        {
            var sourceOrderId = await FastStartReglas.UltimoPedidoAsync(_db, pago.R2.MemberId, ct)
                ?? $"SWEEP-{sponsorMemberId}-W{pago.Ventana}-{now:yyyyMMddHHmm}";
            await _db.CommissionEarnings.AddRangeAsync(
                FastStartReglas.Asientos(sponsorMemberId, pago, sourceOrderId, Actor, now), ct);
            ganadas[pago.Ventana] = pago.Momento;

            _logger.LogInformation(
                "FSB sweep: awarded W{Window} to {Sponsor} at {When} — {R1} — {R2}",
                pago.Ventana, sponsorMemberId, pago.Momento, pago.R1.Nombre, pago.R2.Nombre);
        }

        if (quedan != abierto.Ventanas)
        {
            var countdown = await _db.CommissionCountDowns.FirstAsync(c => c.Id == abierto.CountdownId, ct);
            quedan.Aplicar(countdown, now, Actor);
        }

        return pagos.Count;
    }
}
