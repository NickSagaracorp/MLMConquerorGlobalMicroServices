using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Fast Start Bonus: UNA regla para el alta (FastStartBonusService), el barrido de cada 5 minutos
/// (FastStartBonusSweepJob), el relleno manual del admin y el endpoint del motor (CalculateFastStartBonusHandler).
/// Antes cada uno tenia su copia y el endpoint del motor otra regla distinta (monto completo, sin retener, sin
/// exigir dos reclutas).
/// </summary>
/// <remarks>
/// <para><b>Calificar una ventana.</b> El patrocinador califica en el primer momento en que, dentro de la ventana y
/// sin pasar de ahora, tiene DOS reclutas directos Elite/Turbo inscritos en la ventana y activos a la vez. Ese
/// momento es la fecha de calificacion: la fecha de la ganancia, el inicio de la ventana siguiente y el corte con el
/// que se mide si cada recluta estaba activo (MembershipStatusHistories, como SuscripcionesAlCorte del Car), no el
/// estado de hoy: quien estaba activo al calificar y cancelo despues sigue contando.</para>
/// <para><b>Ventanas.</b> En orden 1, 1 extendida, 2 y 3; cada una se gana una vez en la vida. Al ganar la 1 en su
/// parte normal se abre la 2 desde ese momento (7 dias); al ganar la 2, la 3.</para>
/// <para><b>Decision de Nick.</b> Si la ventana 1 se gana en su parte EXTENDIDA (despues del fin de la normal), las
/// ventanas 2 y 3 se pierden: no se abren ni se pagan. La pantalla (CommissionsService) las oculta con la misma
/// funcion, <see cref="Ventana1GanadaEnExtendida"/>.</para>
/// <para><b>Pago.</b> La mitad al calificar (Pending, fecha de pago = calificacion + PaymentDelayDays) y la otra mitad
/// retenida en una parte por recluta hasta su recompra (<see cref="RebillHolds"/>).</para>
/// </remarks>
public static class FastStartReglas
{
    /// <summary>Niveles de membresia que cuentan como recluta: Elite (3) y Turbo (4).</summary>
    public static readonly int[] NivelesQueCuentan = [3, 4];

    public const int ReclutasPorVentana = 2;
    public const int DiasDeLaVentanaSiguiente = 7;

    /// <summary>
    /// True si la ventana 1 se gano en su parte extendida: despues del fin de la ventana normal y dentro de la
    /// extendida. Entonces las ventanas 2 y 3 se pierden (decision de Nick). La usan el motor y la pantalla.
    /// </summary>
    public static bool Ventana1GanadaEnExtendida(DateTime finVentana1, DateTime finVentana1Extendida, DateTime ganada) =>
        ganada > finVentana1 && ganada <= finVentana1Extendida;

    /// <summary>Las fechas del contador (CommissionCountDowns).</summary>
    public sealed record Ventanas(
        DateTime W1Start, DateTime W1End, DateTime W1xStart, DateTime W1xEnd,
        DateTime W2Start, DateTime W2End, DateTime W3Start, DateTime W3End)
    {
        public static Ventanas De(MemberCommissionCountDown c) => new(
            c.FastStartBonus1Start, c.FastStartBonus1End, c.FastStartBonus1ExtendedStart, c.FastStartBonus1ExtendedEnd,
            c.FastStartBonus2Start, c.FastStartBonus2End, c.FastStartBonus3Start, c.FastStartBonus3End);

        /// <summary>Escribe en el contador las ventanas 2 y 3 si cambiaron; true si cambio algo.</summary>
        public bool Aplicar(MemberCommissionCountDown c, DateTime ahora, string actor)
        {
            if (c.FastStartBonus2Start == W2Start && c.FastStartBonus2End == W2End
                && c.FastStartBonus3Start == W3Start && c.FastStartBonus3End == W3End) return false;
            c.FastStartBonus2Start = W2Start; c.FastStartBonus2End = W2End;
            c.FastStartBonus3Start = W3Start; c.FastStartBonus3End = W3End;
            c.LastUpdateDate = ahora;
            c.LastUpdateBy   = actor;
            return true;
        }
    }

    /// <summary>Un tramo en que la membresia Elite/Turbo del recluta estuvo activa: [Desde, Hasta).</summary>
    public sealed record Periodo(DateTime Desde, DateTime? Hasta);

    /// <summary>Un recluta directo del patrocinador con los tramos en que estuvo activo.</summary>
    public sealed record Recluta(string MemberId, string FirstName, string LastName, DateTime EnrollDate, IReadOnlyList<Periodo> Activo)
    {
        public bool ActivoAl(DateTime t) => Activo.Any(p => p.Desde <= t && (p.Hasta is null || t < p.Hasta));
        public string Nombre => $"{FirstName} {LastName} ({MemberId})";
    }

    /// <summary>Una ventana que se paga: el momento en que se califico y los dos reclutas.</summary>
    public sealed record Pago(int Ventana, CommissionType Tipo, DateTime Momento, Recluta R1, Recluta R2);

    /// <summary>
    /// El primer momento en [<paramref name="inicio"/>, min(<paramref name="ahora"/>, <paramref name="fin"/>)] en que
    /// hay dos reclutas inscritos en la ventana y activos a la vez; null si no lo hay. Los dos son los de alta mas
    /// antigua entre los activos en ese momento.
    /// </summary>
    public static (DateTime Momento, Recluta R1, Recluta R2)? Calificacion(
        IEnumerable<Recluta> reclutas, DateTime inicio, DateTime fin, DateTime ahora)
    {
        var tope = ahora < fin ? ahora : fin;
        if (tope < inicio) return null;

        var enVentana = reclutas.Where(r => r.EnrollDate >= inicio && r.EnrollDate <= fin).ToList();
        if (enVentana.Count < ReclutasPorVentana) return null;

        var momentos = enVentana
            .SelectMany(r => r.Activo.Select(p => p.Desde < inicio ? inicio : p.Desde))
            .Where(t => t <= tope)
            .Distinct()
            .OrderBy(t => t);
        foreach (var t in momentos)
        {
            var activos = enVentana.Where(r => r.ActivoAl(t))
                .OrderBy(r => r.EnrollDate).ThenBy(r => r.MemberId, StringComparer.Ordinal)
                .Take(ReclutasPorVentana)
                .ToList();
            if (activos.Count == ReclutasPorVentana) return (t, activos[0], activos[1]);
        }
        return null;
    }

    /// <summary>
    /// Evalua las ventanas de un patrocinador (funcion pura). <paramref name="ganadas"/>: ventana → fecha en que se
    /// gano (ganancia no cancelada). Sin <paramref name="soloVentana"/> solo se evaluan las ventanas abiertas ahora;
    /// con ella (relleno manual), esa ventana aunque ya haya cerrado. Devuelve los pagos y las ventanas que quedan
    /// (la 2 o la 3 abiertas desde la calificacion).
    /// </summary>
    public static (List<Pago> Pagos, Ventanas Ventanas) Evaluar(
        Ventanas v,
        IReadOnlyDictionary<int, CommissionType> tipos,
        IReadOnlyDictionary<int, DateTime> ganadas,
        IReadOnlyList<Recluta> reclutas,
        DateTime ahora,
        int? soloVentana = null)
    {
        var pagos = new List<Pago>();
        var ganadasAhora = new Dictionary<int, DateTime>(ganadas);
        var usados = new HashSet<string>(StringComparer.Ordinal);
        var lista = new List<(int Ventana, DateTime Inicio, DateTime Fin)>
        {
            (1, v.W1Start, v.W1End), (1, v.W1xStart, v.W1xEnd), (2, v.W2Start, v.W2End), (3, v.W3Start, v.W3End)
        };

        for (var i = 0; i < lista.Count; i++)
        {
            var (ventana, inicio, fin) = lista[i];
            if (soloVentana is { } sola && ventana != sola) continue;
            if (inicio == default || ahora < inicio) continue;
            if (soloVentana is null && ahora > fin) continue;
            if (!tipos.TryGetValue(ventana, out var tipo) || (tipo.ActiveAmount ?? 0m) <= 0) continue;
            if (ganadasAhora.ContainsKey(ventana)) continue;
            if (ventana >= 2 && ganadasAhora.TryGetValue(1, out var g1) && Ventana1GanadaEnExtendida(v.W1End, v.W1xEnd, g1))
                continue; // decision de Nick: se perdieron

            var cal = Calificacion(reclutas.Where(r => !usados.Contains(r.MemberId)), inicio, fin, ahora);
            if (cal is not { } c) continue;

            pagos.Add(new Pago(ventana, tipo, c.Momento, c.R1, c.R2));
            ganadasAhora[ventana] = c.Momento;
            usados.Add(c.R1.MemberId);
            usados.Add(c.R2.MemberId);

            // Abre la siguiente desde la calificacion, para evaluarla en esta misma pasada. La 1 ganada en la
            // extendida no abre nada.
            var siguiente = new DateTime[] { c.Momento, c.Momento.AddDays(DiasDeLaVentanaSiguiente) };
            if (ventana == 1 && !Ventana1GanadaEnExtendida(v.W1End, v.W1xEnd, c.Momento))
            {
                v = v with { W2Start = siguiente[0], W2End = siguiente[1] };
                lista[2] = (2, siguiente[0], siguiente[1]);
            }
            else if (ventana == 2)
            {
                v = v with { W3Start = siguiente[0], W3End = siguiente[1] };
                lista[3] = (3, siguiente[0], siguiente[1]);
            }
        }
        return (pagos, v);
    }

    /// <summary>
    /// Las ganancias de una ventana pagada: la primera mitad Pending y la segunda retenida, una parte por recluta.
    /// </summary>
    public static List<CommissionEarning> Asientos(
        string sponsorMemberId, Pago pago, string sourceOrderId, string actor, DateTime ahora)
    {
        var total = pago.Tipo.ActiveAmount ?? 0m;
        var mitad = total / 2m;
        if (mitad <= 0) return [];

        var asientos = new List<CommissionEarning>
        {
            new()
            {
                BeneficiaryMemberId = sponsorMemberId,
                SourceMemberId      = pago.R2.MemberId,
                SourceOrderId       = sourceOrderId,
                CommissionTypeId    = pago.Tipo.Id,
                Amount              = mitad,
                Status              = CommissionEarningStatus.Pending,
                EarnedDate          = pago.Momento,
                PaymentDate         = pago.Momento.AddDays(pago.Tipo.PaymentDelayDays),
                PeriodDate          = pago.Momento.Date,
                Notes               = $"{pago.R1.Nombre} — {pago.R2.Nombre}",
                CreatedBy           = actor,
                CreationDate        = ahora,
                LastUpdateDate      = ahora
            }
        };
        // La otra mitad queda retenida hasta la recompra del mes siguiente de cada recluta (plan p. 4).
        asientos.AddRange(RebillHolds.Hold(
            sponsorMemberId, pago.Tipo.Id, total - mitad,
            [(pago.R1.MemberId, pago.R1.EnrollDate), (pago.R2.MemberId, pago.R2.EnrollDate)],
            pago.Momento, pago.Momento.Date, actor, sourceOrderId));
        return asientos;
    }

    /// <summary>Los tipos FSB activos por ventana (TriggerOrder 1..3); con dos del mismo numero, el de menor Id.</summary>
    public static async Task<Dictionary<int, CommissionType>> TiposAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.CommissionTypes.AsNoTracking()
            .Where(t => t.IsActive && t.IsPaidOnSignup && !t.IsSponsorBonus && t.TriggerOrder >= 1 && t.TriggerOrder <= 3)
            .ToListAsync(ct))
        .GroupBy(t => t.TriggerOrder)
        .ToDictionary(g => g.Key, g => g.OrderBy(t => t.Id).First());

    /// <summary>Ventana → fecha en que se gano (la ganancia no cancelada mas antigua de su tipo).</summary>
    public static async Task<Dictionary<int, DateTime>> GanadasAsync(
        AppDbContext db, string sponsorMemberId, IReadOnlyDictionary<int, CommissionType> tipos, CancellationToken ct = default)
    {
        var porTipo = tipos.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        var ids = porTipo.Keys.ToList();
        var filas = await db.CommissionEarnings.AsNoTracking()
            .Where(e => e.BeneficiaryMemberId == sponsorMemberId && ids.Contains(e.CommissionTypeId)
                     && e.Status != CommissionEarningStatus.Cancelled)
            .Select(e => new { e.CommissionTypeId, e.EarnedDate })
            .ToListAsync(ct);
        return filas.GroupBy(f => porTipo[f.CommissionTypeId]).ToDictionary(g => g.Key, g => g.Min(f => f.EarnedDate));
    }

    /// <summary>
    /// Tramos activos de las membresias Elite/Turbo de cada miembro, con la misma lectura que SuscripcionesAlCorte:
    /// el estado en un momento es el OldStatus del primer cambio posterior (MembershipStatusHistories) o, si no hubo
    /// cambios despues, el de hoy. Cada tramo empieza, como pronto, en la creacion de la suscripcion.
    /// </summary>
    public static async Task<Dictionary<string, List<Periodo>>> ActividadAsync(
        AppDbContext db, IReadOnlyCollection<string> memberIds, CancellationToken ct = default)
    {
        var resultado = new Dictionary<string, List<Periodo>>(StringComparer.Ordinal);
        var ids = memberIds.Distinct().ToList();
        if (ids.Count == 0) return resultado;

        var subs = await db.MembershipSubscriptions.AsNoTracking()
            .Where(s => ids.Contains(s.MemberId) && !s.IsDeleted && NivelesQueCuentan.Contains(s.MembershipLevelId))
            .Select(s => new { s.Id, s.MemberId, s.SubscriptionStatus, s.StartDate, s.CreationDate })
            .ToListAsync(ct);
        if (subs.Count == 0) return resultado;

        var subIds = subs.Select(s => s.Id).ToList();
        var cambios = (await db.MembershipStatusHistories.AsNoTracking()
                .Where(h => subIds.Contains(h.SubscriptionId) && h.OldStatus != null)
                .Select(h => new { h.SubscriptionId, h.ChangedAt, h.Id, OldStatus = h.OldStatus!.Value })
                .ToListAsync(ct))
            .ToLookup(h => h.SubscriptionId);

        foreach (var s in subs)
        {
            var desde = s.StartDate == default || s.CreationDate < s.StartDate ? s.CreationDate : s.StartDate;
            var tramos = Periodos(desde, s.SubscriptionStatus,
                cambios[s.Id].OrderBy(c => c.ChangedAt).ThenBy(c => c.Id).Select(c => (c.ChangedAt, c.OldStatus)).ToList());
            if (!resultado.TryGetValue(s.MemberId, out var lista)) resultado[s.MemberId] = lista = [];
            lista.AddRange(tramos);
        }
        return resultado;
    }

    /// <summary>
    /// Tramos activos de una suscripcion desde <paramref name="desde"/>: entre dos cambios, el estado es el OldStatus
    /// del cambio siguiente; despues del ultimo, el <paramref name="actual"/>.
    /// </summary>
    public static List<Periodo> Periodos(DateTime desde, MembershipStatus actual, IReadOnlyList<(DateTime ChangedAt, MembershipStatus OldStatus)> cambios)
    {
        var tramos = new List<Periodo>();
        var inicio = desde;
        for (var i = 0; i <= cambios.Count; i++)
        {
            var hasta  = i < cambios.Count ? cambios[i].ChangedAt : (DateTime?)null;
            var estado = i < cambios.Count ? cambios[i].OldStatus : actual;
            if (hasta is { } h && h <= inicio) continue; // tramo vacio (antes del inicio)
            if (estado == MembershipStatus.Active) tramos.Add(new Periodo(inicio, hasta));
            if (hasta is { } fin) inicio = fin;
        }
        // Junta tramos contiguos.
        var juntos = new List<Periodo>();
        foreach (var t in tramos)
        {
            if (juntos.Count > 0 && juntos[^1].Hasta == t.Desde) juntos[^1] = juntos[^1] with { Hasta = t.Hasta };
            else juntos.Add(t);
        }
        return juntos;
    }

    /// <summary>
    /// Los reclutas directos del patrocinador inscritos desde <paramref name="desde"/> con membresia Elite/Turbo, con
    /// sus tramos activos (ninguno puede empezar antes de su alta). Sin <paramref name="excluir"/>.
    /// </summary>
    public static async Task<List<Recluta>> ReclutasAsync(
        AppDbContext db, string sponsorMemberId, DateTime desde, string? excluir, CancellationToken ct = default)
    {
        var perfiles = await db.MemberProfiles.AsNoTracking()
            .Where(m => m.SponsorMemberId == sponsorMemberId && m.EnrollDate >= desde && m.MemberId != excluir)
            .Select(m => new { m.MemberId, m.FirstName, m.LastName, m.EnrollDate })
            .ToListAsync(ct);
        var actividad = await ActividadAsync(db, perfiles.Select(p => p.MemberId).ToList(), ct);
        return perfiles
            .Where(p => actividad.ContainsKey(p.MemberId))
            .Select(p => ConActividad(p.MemberId, p.FirstName, p.LastName, p.EnrollDate, actividad[p.MemberId]))
            .ToList();
    }

    /// <summary>Un recluta con sus tramos recortados a su fecha de alta.</summary>
    public static Recluta ConActividad(string memberId, string firstName, string lastName, DateTime enrollDate, IEnumerable<Periodo> tramos) =>
        new(memberId, firstName, lastName, enrollDate,
            tramos.Where(t => t.Hasta is null || t.Hasta > enrollDate)
                  .Select(t => t.Desde < enrollDate ? t with { Desde = enrollDate } : t)
                  .OrderBy(t => t.Desde)
                  .ToList());

    /// <summary>
    /// Si la ventana 3 no tiene fechas pero la 2 ya se gano (binario viejo), la 3 empieza cuando se gano la 2.
    /// </summary>
    public static void RepararVentana3(MemberCommissionCountDown c, IReadOnlyDictionary<int, DateTime> ganadas)
    {
        if (c.FastStartBonus3Start != default || !ganadas.TryGetValue(2, out var g2)) return;
        c.FastStartBonus3Start = g2;
        c.FastStartBonus3End   = g2.AddDays(DiasDeLaVentanaSiguiente);
    }

    /// <summary>El ultimo pedido Completed del miembro (pedido de origen de la primera mitad), o null.</summary>
    public static Task<string?> UltimoPedidoAsync(AppDbContext db, string memberId, CancellationToken ct = default) =>
        db.Orders.AsNoTracking()
            .Where(o => o.MemberId == memberId && o.Status == OrderStatus.Completed)
            .OrderByDescending(o => o.CreationDate)
            .Select(o => o.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Evalua y asienta (sin guardar) el FSB de UN patrocinador: lo usan el alta, el relleno manual del admin y el
    /// endpoint del motor. El contador se lee seguido y se actualiza en el contexto (quien llama guarda).
    /// <paramref name="nuevo"/>: en el alta, el miembro que se esta activando (activo desde ahora; su suscripcion
    /// aun no esta guardada). <paramref name="ignorarGanada"/>: en un relleno con force, la ventana cuyas ganancias
    /// quien llama acaba de cancelar.
    /// </summary>
    public static async Task<(List<Pago> Pagos, List<CommissionEarning> Asientos)> CalcularPatrocinadorAsync(
        AppDbContext db,
        string sponsorMemberId,
        DateTime ahora,
        string actor,
        Func<Pago, Task<string>> pedidoDeOrigen,
        Recluta? nuevo = null,
        int? soloVentana = null,
        int? ignorarGanada = null,
        CancellationToken ct = default)
    {
        var vacio = (new List<Pago>(), new List<CommissionEarning>());

        var userId = await db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == sponsorMemberId).Select(m => m.UserId).FirstOrDefaultAsync(ct);
        if (userId == default) return vacio;

        var contador = await db.CommissionCountDowns.FirstOrDefaultAsync(c => c.MemberId == userId, ct);
        if (contador is null) return vacio;

        var tipos = await TiposAsync(db, ct);
        if (tipos.Count == 0) return vacio;

        var ganadas = await GanadasAsync(db, sponsorMemberId, tipos, ct);
        RepararVentana3(contador, ganadas);
        if (ignorarGanada is { } ig) ganadas.Remove(ig);

        var v = Ventanas.De(contador);
        var desde = new[] { v.W1Start, v.W1xStart, v.W2Start, v.W3Start }.Where(d => d != default).DefaultIfEmpty(ahora).Min();
        var reclutas = await ReclutasAsync(db, sponsorMemberId, desde, nuevo?.MemberId, ct);
        if (nuevo is not null) reclutas.Add(nuevo);

        var (pagos, quedan) = Evaluar(v, tipos, ganadas, reclutas, ahora, soloVentana);

        var asientos = new List<CommissionEarning>();
        foreach (var pago in pagos)
            asientos.AddRange(Asientos(sponsorMemberId, pago, await pedidoDeOrigen(pago), actor, ahora));
        if (asientos.Count > 0) await db.CommissionEarnings.AddRangeAsync(asientos, ct);

        quedan.Aplicar(contador, ahora, actor);
        return (pagos, asientos);
    }
}
