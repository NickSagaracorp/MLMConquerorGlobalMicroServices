using Hangfire;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.SignupAPI.Jobs;

/// <summary>
/// HangFire recurring job — every 5 minutes.
/// Pays FSB1/2/3 to any sponsor who has qualified (2 Elite/Turbo members enrolled in an open window)
/// but hasn't been paid yet, and repairs FSB3 window dates that were never written (FSB2 earned
/// against an old binary that lacked the date-advance code).
///
/// Por conjuntos: una lectura de los contadores con una ventana abierta (con el MemberId del
/// patrocinador), una de lo ya ganado y una de los reclutas que caen en alguna de sus ventanas;
/// la decision se toma en memoria y solo se escribe para quien cobra. Antes eran unas tres
/// consultas por contador abierto (129 mil en el millon de escala) cada 5 minutos.
/// </summary>
[Queue("signups")]
[DisableConcurrentExecution(timeoutInSeconds: 600)]
public class FastStartBonusSweepJob
{
    private static readonly int[] EligibleLevelIds = [3, 4];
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

    private sealed record Abierto(
        string CountdownId, string SponsorMemberId,
        DateTime W1Start, DateTime W1End, DateTime W1xStart, DateTime W1xEnd,
        DateTime W2Start, DateTime W2End, DateTime W3Start, DateTime W3End);

    private sealed record Recluta(string SponsorMemberId, string MemberId, string FirstName, string LastName, DateTime EnrollDate);

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var now = _dateTime.Now;

        var fsbTypes = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.IsActive && t.IsPaidOnSignup && !t.IsSponsorBonus
                     && t.TriggerOrder >= 1 && t.TriggerOrder <= 3)
            .ToListAsync(ct);

        var typeByTrigger = fsbTypes.GroupBy(t => t.TriggerOrder).ToDictionary(g => g.Key, g => g.First());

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
                .Select(x => new Abierto(
                    x.c.Id, x.MemberId,
                    x.c.FastStartBonus1Start, x.c.FastStartBonus1End,
                    x.c.FastStartBonus1ExtendedStart, x.c.FastStartBonus1ExtendedEnd,
                    x.c.FastStartBonus2Start, x.c.FastStartBonus2End,
                    x.c.FastStartBonus3Start, x.c.FastStartBonus3End))
                .ToListAsync(ct))
            .DistinctBy(a => a.CountdownId)
            .ToList();

        if (abiertos.Count == 0) return;

        // Lo ya ganado (no cancelado) por esos patrocinadores, en una sola lectura.
        var fsbTypeIds = typeByTrigger.Values.Select(t => t.Id).ToArray();
        var ganados = (await (
                from e in _db.CommissionEarnings.AsNoTracking()
                where fsbTypeIds.Contains(e.CommissionTypeId) && e.Status != CommissionEarningStatus.Cancelled
                join a in abiertosQuery on e.BeneficiaryMemberId equals a.MemberId
                select new { e.BeneficiaryMemberId, e.CommissionTypeId })
                .Distinct()
                .ToListAsync(ct))
            .Select(x => (x.BeneficiaryMemberId, x.CommissionTypeId))
            .ToHashSet();

        // Reclutas Elite/Turbo activos inscritos dentro de alguna ventana de su patrocinador.
        // EXISTS y no JOIN con las suscripciones: quien tiene dos activas cuenta una vez.
        var activos = _db.MembershipSubscriptions.AsNoTracking()
            .Where(s => s.SubscriptionStatus == MembershipStatus.Active && EligibleLevelIds.Contains(s.MembershipLevelId));
        var reclutas = (await (
                from a in abiertosQuery
                join m in _db.MemberProfiles.AsNoTracking() on a.MemberId equals m.SponsorMemberId
                where (a.c.FastStartBonus1Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus1End)
                   || (a.c.FastStartBonus1ExtendedStart <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus1ExtendedEnd)
                   || (a.c.FastStartBonus2Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus2End)
                   || (a.c.FastStartBonus3Start         <= m.EnrollDate && m.EnrollDate <= a.c.FastStartBonus3End)
                where activos.Any(s => s.MemberId == m.MemberId)
                select new Recluta(a.MemberId, m.MemberId, m.FirstName, m.LastName, m.EnrollDate))
                .ToListAsync(ct))
            .DistinctBy(r => (r.SponsorMemberId, r.MemberId))
            .ToLookup(r => r.SponsorMemberId);

        int awarded = 0;

        foreach (var abierto in abiertos)
        {
            var mios = reclutas[abierto.SponsorMemberId].OrderBy(r => r.EnrollDate).ToList();
            if (mios.Count < 2) continue;

            try
            {
                var earnedCount = await ProcessSponsorAsync(abierto, mios, ganados, now, typeByTrigger, ct);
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
            var ganado = fechas[c.Id];
            c.FastStartBonus3Start = ganado;
            c.FastStartBonus3End   = ganado.AddDays(7);
            c.LastUpdateDate       = now;
            c.LastUpdateBy         = Actor;
        }
        await _db.SaveChangesAsync(ct);
        _db.ChangeTracker.Clear();
    }

    /// <summary>
    /// Evalua las ventanas abiertas de un patrocinador con sus reclutas ya leidos. Al pagar la
    /// ventana 1 se abre la 2 (y al pagar la 2, la 3) desde ahora, en memoria, por si ya califica.
    /// Solo se lee de la base cuando hay que pagar: el pedido de origen y el contador a actualizar.
    /// </summary>
    private async Task<int> ProcessSponsorAsync(
        Abierto abierto,
        List<Recluta> reclutas,
        HashSet<(string, int)> ganados,
        DateTime now,
        Dictionary<int, CommissionType> typeByTrigger,
        CancellationToken ct)
    {
        var sponsorMemberId = abierto.SponsorMemberId;
        var ventanas = new List<(int TriggerOrder, DateTime Start, DateTime End)>
        {
            (1, abierto.W1Start,  abierto.W1End),
            (1, abierto.W1xStart, abierto.W1xEnd),
            (2, abierto.W2Start,  abierto.W2End),
            (3, abierto.W3Start,  abierto.W3End),
        };

        MemberCommissionCountDown? countdown = null;
        int earned = 0;

        for (var i = 0; i < ventanas.Count; i++)
        {
            var (triggerOrder, winStart, winEnd) = ventanas[i];

            if (winStart == default || now < winStart || now > winEnd) continue;
            if (!typeByTrigger.TryGetValue(triggerOrder, out var commType)) continue;
            if (ganados.Contains((sponsorMemberId, commType.Id))) continue;

            var eligible = reclutas.Where(r => r.EnrollDate >= winStart && r.EnrollDate <= winEnd).Take(2).ToList();
            if (eligible.Count < 2) continue;

            var amount = (commType.ActiveAmount ?? 0m) / 2m;
            if (amount <= 0) continue;

            var m1 = eligible[0];
            var m2 = eligible[1];
            var notes = $"{m1.FirstName} {m1.LastName} ({m1.MemberId}) — {m2.FirstName} {m2.LastName} ({m2.MemberId})";

            var sourceOrderId = await _db.Orders
                .AsNoTracking()
                .Where(o => o.MemberId == m2.MemberId && o.Status == OrderStatus.Completed)
                .OrderByDescending(o => o.CreationDate)
                .Select(o => o.Id)
                .FirstOrDefaultAsync(ct)
                ?? $"SWEEP-{sponsorMemberId}-W{triggerOrder}-{now:yyyyMMddHHmm}";

            await _db.CommissionEarnings.AddAsync(new CommissionEarning
            {
                BeneficiaryMemberId = sponsorMemberId,
                SourceMemberId      = m2.MemberId,
                SourceOrderId       = sourceOrderId,
                CommissionTypeId    = commType.Id,
                Amount              = amount,
                Status              = CommissionEarningStatus.Pending,
                EarnedDate          = now,
                PaymentDate         = now.AddDays(commType.PaymentDelayDays),
                PeriodDate          = now.Date,
                Notes               = notes,
                CreatedBy           = Actor,
                CreationDate        = now,
                LastUpdateDate      = now
            }, ct);

            // La otra mitad, retenida hasta la recompra de cada miembro (plan p. 4).
            await _db.CommissionEarnings.AddRangeAsync(RebillHolds.Hold(
                sponsorMemberId, commType.Id, (commType.ActiveAmount ?? 0m) - amount,
                [(m1.MemberId, m1.EnrollDate), (m2.MemberId, m2.EnrollDate)],
                now, now.Date, Actor, sourceOrderId), ct);

            ganados.Add((sponsorMemberId, commType.Id));

            // Abre la siguiente ventana desde ahora para evaluarla en esta misma pasada.
            if (triggerOrder is 1 or 2)
            {
                countdown ??= await _db.CommissionCountDowns.FirstAsync(c => c.Id == abierto.CountdownId, ct);
                var siguiente = triggerOrder + 1;
                if (siguiente == 2)
                {
                    countdown.FastStartBonus2Start = now;
                    countdown.FastStartBonus2End   = now.AddDays(7);
                }
                else
                {
                    countdown.FastStartBonus3Start = now;
                    countdown.FastStartBonus3End   = now.AddDays(7);
                }
                countdown.LastUpdateDate = now;
                countdown.LastUpdateBy   = Actor;
                var idx = ventanas.FindIndex(v => v.TriggerOrder == siguiente);
                ventanas[idx] = (siguiente, now, now.AddDays(7));
            }

            _logger.LogInformation(
                "FSB sweep: awarded W{Window} ${Amount} to {Sponsor} — {Notes}",
                triggerOrder, amount, sponsorMemberId, notes);

            earned++;
        }

        return earned;
    }
}
