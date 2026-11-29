using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

// ─────────────────────────────────────────────────────────────────────────────────────────────────
// Emulacion de recompras (plan p. 4 y 8) y del Rank Achievement Bonus (p. 6 y 12).
//
//   dotnet run --project MLMConquerorGlobalEdition.EmulacionRecompra -- [opciones]
//     --fsb N        calificaciones de Fast Start a emular (300)
//     --boost N      calificaciones de Boost Gold a emular (60)
//     --exito P      probabilidad de que un miembro recompre (0.75)
//     --tarde P      de los que recompran, cuantos llegan despues de la gracia (0.10)
//     --semilla N    semilla del azar (42)
//     --rangos N     cierres diarios del Rank Achievement Bonus a emular (0 = no)
//     --sin-base     sin el punto de partida: muestra lo que pagaria si no se hubiera sembrado
//     --boost-semanas yyyy-MM-dd,...  corre el Boost real de esas semanas (lunes) y reparte por nivel
//     --medir        corre los procesos de comisiones reales y mide tiempo y viajes a la base
//     --medir-fsb    mide el barrido de Fast Start como era y como queda (cada uno se deshace)
//     --medir-barridos  Boost, Car y Presidential como sus barridos, dos veces (la segunda sale por la marca)
//     --fsb-solo-despues  con --medir-fsb, solo la version nueva (la vieja pasa de 2 h 20 min en escala)
//     --sql-lentos   imprime las consultas de mas de 200 ms
//     --medir-pantallas   pantallas del Car (mes anterior) y del Boost (semana anterior) para un equipo grande y uno mediano
//     --medir-foto   escribe la foto diaria de puntos de ayer sin pagos y mide las lecturas de las pantallas (se deshace)
//     --escala       leer la base de escala (solo con la transaccion que se deshace)
//     --guardar      dejar los cambios (solo en la base local)
//
// Usa el codigo real: RebillHolds.Hold retiene las mitades como lo hacen el alta y el Boost, el
// disparador de la recompra y el barrido son RebillHoldResolver, y los rangos el manejador del cierre.
// ─────────────────────────────────────────────────────────────────────────────────────────────────

const string Local = "Server=localhost;Database=MLMConquerorGlobalEditionDb;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";
const string Escala = "Server=localhost;Database=MLMConquerorGlobalEditionDb_Escala;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true";
const string Actor = "emulacion-recompra";

var o = Opciones.Leer(args);
if (o.Guardar && o.Escala)
{
    Console.Error.WriteLine("--guardar no se permite con --escala: la base de escala solo se lee.");
    return 2;
}

var viajes = new Viajes { Lentos = args.Contains("--sql-lentos") };
await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
    .UseSqlServer(o.Escala ? Escala : Local, s => s.CommandTimeout(900)).AddInterceptors(viajes).Options);
await using var tx = await db.Database.BeginTransactionAsync();

var azar = new Random(o.Semilla);
var hoy = HoraNuevaYork.Ahora.Date;
Console.WriteLine($"Base: {(o.Escala ? "ESCALA" : "local")} · semilla {o.Semilla} · exito {o.Exito:P0} · tarde {o.Tarde:P0} · {(o.Guardar ? "GUARDA" : "se deshace al final")}");
Console.WriteLine();

// ── 1. Calificaciones emuladas con miembros reales ──────────────────────────────────────────────
var fsbType = await db.CommissionTypes.AsNoTracking()
    .FirstAsync(t => t.IsActive && t.IsPaidOnSignup && !t.IsSponsorBonus && t.TriggerOrder == 1);
var boostType = await db.CommissionTypes.AsNoTracking()
    .Where(t => t.IsActive && t.CommissionCategoryId == 4 && t.TriggerOrder > 0)
    .OrderBy(t => t.LifeTimeRank).FirstAsync();

// Miembros con membresia Elite/Turbo activa: los que pueden recomprar.
var activas = await db.MembershipSubscriptions.AsNoTracking()
    .Where(s => s.SubscriptionStatus == MembershipStatus.Active && (s.MembershipLevelId == 3 || s.MembershipLevelId == 4))
    .Join(db.MemberProfiles.AsNoTracking(), s => s.MemberId, m => m.MemberId, (s, m) => new { s.MemberId, s.Id, m.SponsorMemberId })
    .ToListAsync();
var suscripcion = activas.GroupBy(a => a.MemberId).ToDictionary(g => g.Key, g => g.First().Id);
Console.WriteLine($"{activas.Count:N0} membresias Elite/Turbo activas en la base.");

// Fast Start: patrocinadores con al menos dos inscritos Elite/Turbo activos.
var patrocinios = activas.Where(a => a.SponsorMemberId != null)
    .GroupBy(a => a.SponsorMemberId!)
    .Where(g => g.Select(x => x.MemberId).Distinct().Count() >= 2)
    .Select(g => (Sponsor: g.Key, Miembros: g.Select(x => x.MemberId).Distinct().Take(2).ToArray()))
    .OrderBy(_ => azar.Next()).Take(o.Fsb).ToList();

// Boost: uplines con rango de por vida Gold o mas y seis miembros al azar de los activos.
var gold = await db.MemberRankHistories.AsNoTracking()
    .Join(db.RankDefinitions.AsNoTracking(), h => h.RankDefinitionId, d => d.Id, (h, d) => new { h.MemberId, d.SortOrder })
    .GroupBy(x => x.MemberId).Where(g => g.Max(x => x.SortOrder) >= 2).Select(g => g.Key).ToListAsync();
var pool = activas.Select(a => a.MemberId).Distinct().ToArray();
var boosts = gold.OrderBy(_ => azar.Next()).Take(o.Boost)
    .Select(u => (Upline: u, Miembros: Enumerable.Range(0, 6).Select(_ => pool[azar.Next(pool.Length)]).Distinct().ToArray()))
    .ToList();

// Cada miembro se dio de alta en algun dia de las dos semanas previas a la calificacion.
var calificacion = hoy;
var alta = new Dictionary<string, DateTime>();
DateTime AltaDe(string m) => alta.TryGetValue(m, out var d) ? d : alta[m] = calificacion.AddDays(-azar.Next(0, 14)).AddHours(9);

var retenidas = new List<CommissionEarning>();
var primeras = new List<CommissionEarning>();
foreach (var (sponsor, miembros) in patrocinios)
{
    var mitad = (fsbType.ActiveAmount ?? 0m) / 2m;
    primeras.Add(Primera(sponsor, fsbType, mitad, calificacion));
    retenidas.AddRange(RebillHolds.Hold(sponsor, fsbType.Id, (fsbType.ActiveAmount ?? 0m) - mitad,
        miembros.Select(m => (m, AltaDe(m))).ToList(), calificacion, calificacion, Actor));
}
foreach (var (upline, miembros) in boosts)
{
    var total = boostType.ActiveAmount ?? 0m;
    var mitad = Math.Round(total / 2, 2);
    primeras.Add(Primera(upline, boostType, mitad, calificacion));
    retenidas.AddRange(RebillHolds.Hold(upline, boostType.Id, total - mitad,
        miembros.Select(m => (m, AltaDe(m))).ToList(), calificacion, calificacion, Actor));
}
db.CommissionEarnings.AddRange(primeras);
db.CommissionEarnings.AddRange(retenidas);
await db.SaveChangesAsync();
Console.WriteLine($"Calificaciones: {patrocinios.Count} Fast Start ({fsbType.Name}) y {boosts.Count} Boost ({boostType.Name}).");
Console.WriteLine($"Segundas mitades retenidas: {retenidas.Count} partes por {retenidas.Sum(e => e.Amount):C}, de {alta.Count} miembros.");
Console.WriteLine();

// ── 2. El resultado de la recompra de cada miembro, al azar ─────────────────────────────────────
var destino = new Dictionary<string, (string Caso, DateTime? Fecha)>();
foreach (var (m, a) in alta)
{
    var vence = RebillHolds.DeadlineFor(a);
    var mes = a.AddMonths(1);
    if (azar.NextDouble() >= o.Exito) destino[m] = ("sin recompra", null);
    else if (azar.NextDouble() < o.Tarde) destino[m] = ("tarde", vence.AddDays(azar.Next(1, 11)));
    else destino[m] = ("a tiempo", mes.AddDays(azar.Next(0, RebillHolds.GraceDays + 1)).AddHours(azar.Next(0, 9)));
}

// ── 3. La linea de tiempo, dia por dia: disparador de cada recompra y barrido al cierre ────────
var resolver = new RebillHoldResolver(db);
var fin = retenidas.Count == 0 ? calificacion.AddDays(-1) : retenidas.Max(e => e.RebillDeadline!.Value).Date.AddDays(12);
int porDisparador = 0, porBarrido = 0, vencidas = 0;
var reloj = Stopwatch.StartNew();
for (var dia = calificacion; dia <= fin; dia = dia.AddDays(1))
{
    foreach (var (m, d) in destino.Where(x => x.Value.Fecha?.Date == dia).OrderBy(x => x.Value.Fecha))
    {
        db.Orders.Add(new Orders
        {
            Id = $"EMU-{Guid.NewGuid():N}", MemberId = m, MembershipSubscriptionId = suscripcion.GetValueOrDefault(m),
            TotalAmount = 99m, Status = OrderStatus.Completed, OrderDate = d.Fecha!.Value,
            Notes = "Emulacion de recompra", CreatedBy = Actor, CreationDate = d.Fecha.Value,
        });
        await db.SaveChangesAsync();
        // Lo que haria CommissionTriggerDispatcher al entrar la recompra.
        porDisparador += (await resolver.ResolveAsync(d.Fecha.Value.AddMinutes(5), m, Actor)).Released;
    }
    // Lo que haria RebillHoldSweepJob al final del dia.
    var barrido = await resolver.ResolveAsync(dia.AddHours(23).AddMinutes(15), actor: Actor);
    porBarrido += barrido.Released;
    vencidas += barrido.Expired;
}
reloj.Stop();

// ── 4. Resultado y verificacion contra lo esperado ─────────────────────────────────────────────
var ids = retenidas.Select(e => e.Id).ToHashSet();
var final = await db.CommissionEarnings.AsNoTracking().Where(e => ids.Contains(e.Id)).ToListAsync();
var errores = final.Where(e =>
{
    var (caso, _) = destino[e.SourceMemberId!];
    var esperado = caso == "a tiempo" ? CommissionEarningStatus.Pending : CommissionEarningStatus.Cancelled;
    return e.Status != esperado;
}).ToList();

Console.WriteLine($"Miembros: {destino.Count(d => d.Value.Caso == "a tiempo")} recompran a tiempo, " +
                  $"{destino.Count(d => d.Value.Caso == "tarde")} tarde, {destino.Count(d => d.Value.Caso == "sin recompra")} sin recompra.");
Console.WriteLine($"Linea de tiempo: {calificacion:dd-MMM} a {fin:dd-MMM-yyyy}, {reloj.Elapsed.TotalSeconds:N1} s.");
Console.WriteLine();
Console.WriteLine($"{"Bono",-12}{"Partes",8}{"Liberadas",11}{"Monto",13}{"Perdidas",10}{"Monto",13}{"1a mitad",13}{"Total pagado",14}");
foreach (var (nombre, tipo) in new[] { ("Fast Start", fsbType.Id), ("Boost", boostType.Id) })
{
    var p = final.Where(e => e.CommissionTypeId == tipo).ToList();
    var lib = p.Where(e => e.Status == CommissionEarningStatus.Pending).ToList();
    var per = p.Where(e => e.Status == CommissionEarningStatus.Cancelled).ToList();
    var prim = primeras.Where(e => e.CommissionTypeId == tipo).Sum(e => e.Amount);
    Console.WriteLine($"{nombre,-12}{p.Count,8}{lib.Count,11}{lib.Sum(e => e.Amount),13:C}{per.Count,10}{per.Sum(e => e.Amount),13:C}{prim,13:C}{prim + lib.Sum(e => e.Amount),14:C}");
}
Console.WriteLine();
Console.WriteLine($"Liberadas por el disparador de la recompra: {porDisparador} · por el barrido: {porBarrido} · vencidas por el barrido: {vencidas}");
Console.WriteLine($"Siguen retenidas al final: {final.Count(e => e.Status == CommissionEarningStatus.OnHold)}");
Console.WriteLine(errores.Count == 0
    ? "Verificacion: todas las partes quedaron como corresponde (a tiempo = liberada; tarde o sin recompra = perdida)."
    : $"Verificacion: {errores.Count} partes NO quedaron como corresponde.");
foreach (var e in final.Where(e => e.CommissionTypeId == fsbType.Id).Take(4))
    Console.WriteLine($"  {e.BeneficiaryMemberId} ← {e.SourceMemberId}: {e.Amount:C} {e.Status} · {destino[e.SourceMemberId!].Caso} · {e.Notes}");

// ── 5. Rank Achievement Bonus: cierres diarios ─────────────────────────────────────────────────
if (o.Rangos > 0)
{
    Console.WriteLine();
    Console.WriteLine($"Rank Achievement Bonus: {o.Rangos} cierres diarios desde hoy con la red como esta.");
    var calificacionDeRangos = new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db));

    // Cuantos califican hoy cada rango (antes de mirar lo ya logrado), para leer el resultado.
    var rangosHoy = (await db.RankDefinitions.AsNoTracking().Where(r => r.SortOrder > 0)
            .Select(r => new { r.Name, r.SortOrder, Req = r.Requirements.OrderBy(q => q.LevelNo).FirstOrDefault() }).ToListAsync())
        .Where(r => r.Req != null).OrderBy(r => r.SortOrder).ToList();
    var idsHoy = await (from s in db.MemberStatistics.AsNoTracking()
                        join m in db.MemberProfiles.AsNoTracking() on s.MemberId equals m.MemberId
                        where m.MemberType == MemberType.Ambassador && m.Status == MLMConquerorGlobalEdition.Domain.Entities.Member.MemberAccountStatus.Active
                           && (s.DualTeamPoints > 0 || s.EnrollmentPoints > 0)
                        select s.MemberId).ToListAsync();
    var fotos = await calificacionDeRangos.GetQualificationInputsForManyAsync(idsHoy);
    Console.WriteLine($"  Pasan la puerta universal: {fotos.Values.Count(f => f.MeetsGate):N0} de {fotos.Count:N0}.");
    foreach (var r in rangosHoy.Take(8))
        Console.WriteLine($"  Califican hoy {r.Name}: {fotos.Values.Count(f => RankQualificationService.Evaluate(f, r.Req!).Qualifies):N0}");
    var logrado = await db.MemberRankAchievementStates.AsNoTracking().GroupBy(s => s.HighestAwardedSortOrder)
        .Select(g => new { g.Key, N = g.Count() }).OrderBy(g => g.Key).ToListAsync();
    Console.WriteLine($"  Punto de partida (rango ya logrado): {string.Join(", ", logrado.Select(x => $"{x.Key}={x.N}"))}");
    if (o.SinBase)
    {
        var borrados = await db.MemberRankAchievementStates.ExecuteDeleteAsync();
        Console.WriteLine($"  --sin-base: {borrados:N0} puntos de partida quitados (dentro de la transaccion).");
    }
    for (var d = 0; d < o.Rangos; d++)
    {
        var dia = hoy.AddDays(d);
        var manejador = new EvaluateRankAchievementsHandler(db, new Reloj(dia.AddHours(2)), new Usuario(), calificacionDeRangos);
        var r2 = Stopwatch.StartNew();
        var res = await manejador.Handle(new EvaluateRankAchievementsCommand(dia), CancellationToken.None);
        db.ChangeTracker.Clear();
        var porRango = await db.CommissionEarnings.AsNoTracking()
            .Where(e => e.PeriodDate == dia && e.CommissionType!.CommissionCategoryId == 10)
            .GroupBy(e => e.CommissionType!.Name)
            .Select(g => new { g.Key, N = g.Select(x => x.BeneficiaryMemberId).Distinct().Count(), Monto = g.Sum(x => x.Amount) })
            .ToListAsync();
        var rachas = await db.MemberRankStreaks.CountAsync();
        Console.WriteLine($"  {dia:dd-MMM}: {res.Value?.SkippedReasons.FirstOrDefault()} {res.Value?.TotalAmountCalculated:C} · {rachas:N0} rachas abiertas · {r2.Elapsed.TotalSeconds:N1} s");
        foreach (var x in porRango.OrderBy(x => x.Key))
            Console.WriteLine($"      {x.Key}: {x.N:N0} ambassadors, {x.Monto:C}");
    }
}

// ── 7. Medicion de los procesos de comisiones ───────────────────────────────────────────────────
if (o.Medir)
{
    Console.WriteLine();
    Console.WriteLine($"{"Proceso",-34}{"Tiempo",10}{"Viajes",10}{"Registros",11}  Detalle");
    async Task Medir(string nombre, Func<Task<string>> paso)
    {
        db.ChangeTracker.Clear();
        viajes.N = 0;
        var w = Stopwatch.StartNew();
        string detalle;
        try { detalle = await paso(); }
        catch (Exception ex) { detalle = "ERROR " + ex.GetBaseException().Message; }
        w.Stop();
        Console.WriteLine($"{nombre,-34}{w.Elapsed.TotalSeconds,9:N1}s{viajes.N,10:N0}  {detalle}");
    }
    string R<T>(MLMConquerorGlobalEdition.SharedKernel.Result<T> r) where T : MLMConquerorGlobalEdition.CommissionEngine.DTOs.CalculationResultResponse
        => r.IsSuccess ? $"{r.Value!.RecordsCreated,9:N0}  {r.Value.TotalAmountCalculated:C}" : $"{"-",9}  {r.ErrorCode}";
    var ahora = HoraNuevaYork.Ahora;
    var relojM = new Reloj(ahora);
    var calif = new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db));
    var lunes = ahora.Date.AddDays(-(((int)ahora.DayOfWeek + 6) % 7)).AddDays(-7);

    // Los calculos solo aceptan periodos cerrados: se mide como si el job corriera al cerrar el periodo de hoy (reloj de
    // manana 00:30 para el dia de hoy, del dia 1 siguiente 01:00 para el mes en curso), que nunca esta calculado.
    var relojCierreDia = new Reloj(ahora.Date.AddDays(1).AddMinutes(30));
    var relojCierreMes = new Reloj(new DateTime(ahora.Year, ahora.Month, 1).AddMonths(1).AddHours(1));
    await Medir("Residual diario", async () => R(await new CalculateDailyResidualHandler(db, relojCierreDia, new Usuario(), calif)
        .Handle(new CalculateDailyResidualCommand(ahora.Date), CancellationToken.None)));
    await Medir("Rank Achievement (cierre)", async () => R(await new EvaluateRankAchievementsHandler(db, relojM, new Usuario(), calif)
        .Handle(new EvaluateRankAchievementsCommand(ahora.Date), CancellationToken.None)));
    // Peor caso: minimo en 0 (dentro de la transaccion) para que se consolide cada miembro con residual.
    var minimo = await db.GlobalParameters.FirstOrDefaultAsync(g => g.Key == "DailyResidualConsolidationMinimum");
    if (minimo is not null) { minimo.Value = "0"; await db.SaveChangesAsync(); }
    await Medir("Consolidacion semanal (minimo 0)", async () =>
    {
        await new DailyResidualConsolidationJob(db, relojM, NullLogger<DailyResidualConsolidationJob>.Instance).ExecuteAsync();
        return "";
    });
    await Medir("  (verificacion, no es del job)", async () =>
    {
        var creditos = db.CommissionEarnings.Where(e => e.CreatedBy == "weekly-consolidation" && e.EarnedDate == ahora);
        var n = await creditos.CountAsync();
        var monto = n == 0 ? 0m : await creditos.SumAsync(e => e.Amount);
        // Verificacion: cada fila pagada apunta a un credito del mismo miembro y los montos cuadran.
        var pagadas = db.DailyResidualEarnings.Where(d => d.CommentedBy == "weekly-consolidation" && d.PaymentDate == ahora);
        var malLigadas = await pagadas.CountAsync(d => !creditos.Any(c => c.Id == d.ConsolidatedIntoCommissionEarningId && c.BeneficiaryMemberId == d.BeneficiaryMemberId));
        var sumaFilas = await pagadas.SumAsync(d => (decimal?)d.Amount) ?? 0m;
        var pendientes = await db.DailyResidualEarnings.CountAsync(d => d.Status == CommissionEarningStatus.Pending);
        return $"{n,9:N0}  {monto:C} · filas {sumaFilas:C} · mal ligadas {malLigadas} · pendientes {pendientes}";
    });
    await Medir($"Boost semana {lunes:dd-MMM}", async () => R(await new CalculateBoostBonusHandler(db, relojM, new Usuario())
        .Handle(new CalculateBoostBonusCommand(lunes), CancellationToken.None)));
    await Medir("Presidential (mes)", async () => R(await new CalculatePresidentialBonusHandler(db, relojCierreMes, new Usuario())
        .Handle(new CalculatePresidentialBonusCommand(ahora.Date), CancellationToken.None)));
    await Medir("Car Bonus (mes)", async () => R(await new CalculateCarBonusHandler(db, relojCierreMes, new Usuario())
        .Handle(new CalculateCarBonusCommand(ahora.Date), CancellationToken.None)));
    // Lecturas del barrido del Builder (cada 10 min), sin escribir: como era y como queda.
    var desdeB = (await db.Orders.AsNoTracking().MaxAsync(x => (DateTime?)x.CreationDate) ?? ahora).AddDays(-7);
    int[] elegibles = [2, 3, 4];
    await Medir("Builder: lecturas antes", async () =>
    {
        var niveles = await MLMConquerorGlobalEdition.Repository.Queries.OrderMembershipLevelQueries
            .GetHighestMembershipLevelIdsByOrderAsync(db, elegibles);
        var n = await db.Orders.AsNoTracking()
            .Where(x => x.Status == OrderStatus.Completed && x.CreationDate >= desdeB && niveles.Keys.Contains(x.Id))
            .CountAsync();
        return $"{n,9:N0}  ({niveles.Count:N0} niveles en memoria)";
    });
    await Medir("Builder: lecturas despues", async () =>
    {
        var ventana = db.Orders.AsNoTracking()
            .Where(x => x.Status == OrderStatus.Completed && x.CreationDate >= desdeB).Select(x => x.Id);
        var niveles = await MLMConquerorGlobalEdition.Repository.Queries.OrderMembershipLevelQueries
            .GetHighestMembershipLevelIdsAsync(db, ventana, elegibles);
        var ids = await ventana.ToListAsync();
        return $"{ids.Count(niveles.ContainsKey),9:N0}  ({niveles.Count:N0} niveles en memoria)";
    });
    await Medir("Barrido de mitades retenidas", async () =>
    {
        var r = await new RebillHoldResolver(db).ResolveAsync(ahora);
        return $"{r.Released + r.Expired,9:N0}  {r.StillWaiting:N0} esperando";
    });
}

// ── 8. Barrido de Fast Start (cada 5 min): como era y como queda, cada uno deshecho a su punto ─────
if (o.MedirFsb)
{
    Console.WriteLine();
    var ahoraF = HoraNuevaYork.Ahora;
    var relojF = new Reloj(ahoraF);
    async Task<string> Pagado()
    {
        var q = db.CommissionEarnings.AsNoTracking().Where(e => e.CreatedBy == "fsb-sweep" && e.EarnedDate == ahoraF);
        var n = await q.CountAsync(e => e.Status == CommissionEarningStatus.Pending);
        var monto = await q.SumAsync(e => (decimal?)e.Amount) ?? 0m;
        var retenidas = await q.CountAsync(e => e.Status == CommissionEarningStatus.OnHold);
        return $"{n:N0} pagos, {retenidas:N0} mitades retenidas, {monto:C}";
    }
    foreach (var (nombre, correr) in new (string, Func<Task>)[]
    {
        ("FSB barrido antes", () => new EmulacionRecompra.Antes.FastStartBonusSweepJobAntes(db, relojF,
            NullLogger<EmulacionRecompra.Antes.FastStartBonusSweepJobAntes>.Instance).ExecuteAsync()),
        ("FSB barrido despues", () => new MLMConquerorGlobalEdition.SignupAPI.Jobs.FastStartBonusSweepJob(db, relojF,
            NullLogger<MLMConquerorGlobalEdition.SignupAPI.Jobs.FastStartBonusSweepJob>.Instance).ExecuteAsync()),
    }.Where(x => !(args.Contains("--fsb-solo-despues") && x.Item1.EndsWith("antes"))))
    {
        await tx.CreateSavepointAsync("fsb");
        db.ChangeTracker.Clear();
        viajes.N = 0;
        var w = Stopwatch.StartNew();
        string detalle;
        try { await correr(); detalle = await Pagado(); }
        catch (Exception ex) { detalle = "ERROR " + ex.GetBaseException().Message; }
        w.Stop();
        Console.WriteLine($"{nombre,-34}{w.Elapsed.TotalSeconds,9:N1}s{viajes.N,10:N0}  {detalle}");
        db.ChangeTracker.Clear();
        await tx.RollbackToSavepointAsync("fsb");
    }
}

// ── 9. Barridos del Boost, Car y Presidential: dos corridas seguidas (la segunda debe salir por la marca) ──
if (args.Contains("--medir-barridos"))
{
    Console.WriteLine();
    Console.WriteLine($"{"Barrido",-34}{"Tiempo",10}{"Viajes",10}  Resultado por periodo");
    var ahoraB = HoraNuevaYork.Ahora;
    var relojB = new Reloj(ahoraB);
    var lunesActual = ahoraB.Date.AddDays(-(((int)ahoraB.DayOfWeek + 6) % 7));
    var mesActual = new DateTime(ahoraB.Year, ahoraB.Month, 1);
    string Res<T>(MLMConquerorGlobalEdition.SharedKernel.Result<T> r) where T : MLMConquerorGlobalEdition.CommissionEngine.DTOs.CalculationResultResponse
        => r.IsSuccess ? $"{r.Value!.RecordsCreated:N0} reg" : (r.ErrorCode == "ALREADY_CALCULATED" ? "ya" : r.ErrorCode ?? "?");
    var pasos = new (string Nombre, Func<Task<string>> Correr)[]
    {
        // Como BoostBonusSweepJob: las 4 semanas completas anteriores.
        ("Boost (4 semanas)", async () =>
        {
            var partes = new List<string>();
            for (var i = 1; i <= 4; i++)
                partes.Add(Res(await new CalculateBoostBonusHandler(db, relojB, new Usuario())
                    .Handle(new CalculateBoostBonusCommand(lunesActual.AddDays(-7 * i)), CancellationToken.None)));
            return string.Join(", ", partes);
        }),
        // Como CarBonusSweepJob: los 3 meses completos anteriores.
        ("Car (3 meses)", async () =>
        {
            var partes = new List<string>();
            for (var i = 1; i <= 3; i++)
                partes.Add(Res(await new CalculateCarBonusHandler(db, relojB, new Usuario())
                    .Handle(new CalculateCarBonusCommand(mesActual.AddMonths(-i)), CancellationToken.None)));
            return string.Join(", ", partes);
        }),
        ("Presidential (mes anterior)", async () => Res(await new CalculatePresidentialBonusHandler(db, relojB, new Usuario())
            .Handle(new CalculatePresidentialBonusCommand(mesActual.AddMonths(-1)), CancellationToken.None))),
    };
    foreach (var corrida in new[] { "1a", "2a" })
        foreach (var (nombre, correr) in pasos)
        {
            db.ChangeTracker.Clear();
            viajes.N = 0;
            var w = Stopwatch.StartNew();
            string detalle;
            try { detalle = await correr(); }
            catch (Exception ex) { detalle = "ERROR " + ex.GetBaseException().Message; }
            w.Stop();
            Console.WriteLine($"{corrida + " " + nombre,-34}{w.Elapsed.TotalSeconds,9:N1}s{viajes.N,10:N0}  {detalle}");
        }
    Console.WriteLine($"Marcas dentro de la transaccion: {await db.CommissionPeriodRuns.CountAsync()}");
}

// ── 10. Pantallas del Car y del Boost de un periodo pasado (solo lecturas) ─────────────────────────
if (args.Contains("--medir-pantallas"))
{
    Console.WriteLine();
    var ahoraP = HoraNuevaYork.Ahora;
    var servicio = new CommissionsService(db, new RelojDePantalla(ahoraP));
    var mesAnterior = new DateTime(ahoraP.Year, ahoraP.Month, 1).AddMonths(-1);
    var semanaAnterior = ahoraP.Date.AddDays(-(((int)ahoraP.DayOfWeek + 6) % 7) - 7);
    // El equipo mas grande (la raiz) y uno mediano (el primero a 4 niveles de la raiz).
    var raiz = await db.GenealogyTree.AsNoTracking().OrderBy(g => g.Level).ThenBy(g => g.Id).Select(g => g.MemberId).FirstAsync();
    var nivelRaiz = await db.GenealogyTree.AsNoTracking().Where(g => g.MemberId == raiz).Select(g => g.Level).FirstAsync();
    var mediano = await db.GenealogyTree.AsNoTracking().Where(g => g.Level == nivelRaiz + 4).OrderBy(g => g.Id)
        .Select(g => g.MemberId).FirstAsync();
    Console.WriteLine($"{"Pantalla",-40}{"Tiempo",10}{"Viajes",10}  Resultado ({mesAnterior:MMM yyyy}, semana del {semanaAnterior:dd-MMM})");
    foreach (var (quien, miembro) in new[] { ("raiz", raiz), ("mediano", mediano) })
        foreach (var (nombre, correr) in new (string, Func<Task<string>>)[]
                 {
                     ("Car stats", async () => { var v = await servicio.GetCarBonusStatsAsync(miembro, mesAnterior);
                         return $"{v.TotalPoints:N0} pts, calificado {v.Qualified}, pagado {v.PaidAmount:C}"; }),
                     ("Car equipo", async () => $"{(await servicio.GetCarBonusAmbassadorsAsync(miembro, mesAnterior)).Count:N0} miembros"),
                     ("Boost stats", async () => { var v = await servicio.GetBoostBonusWeekStatsAsync(miembro, semanaAnterior);
                         return $"Gold {v.GoldCount}/{v.GoldTarget}, Platinum {v.PlatinumCount}/{v.PlatinumTarget}, rango {v.LifetimeRankName}"; }),
                     ("Boost altas", async () => { var v = await servicio.GetBoostBonusEnrollmentsAsync(miembro, semanaAnterior);
                         return $"{v.GoldEnrollments.Count:N0} altas, le cuentan {v.PlatinumEnrollments.Count(a => a.CountsForMe):N0} en Platinum"; }),
                 })
        {
            db.ChangeTracker.Clear();
            viajes.N = 0;
            var w = Stopwatch.StartNew();
            string detalle;
            try { detalle = await correr(); }
            catch (Exception ex) { detalle = "ERROR " + ex.GetBaseException().Message; }
            w.Stop();
            Console.WriteLine($"{quien + " " + nombre,-40}{w.Elapsed.TotalSeconds,9:N1}s{viajes.N,10:N0}  {detalle}");
        }
}

// ── 11. Foto diaria de puntos sin dinero: escribir el dia de ayer y leerlo como las pantallas ─────────
if (args.Contains("--medir-foto"))
{
    Console.WriteLine();
    var ahoraF = HoraNuevaYork.Ahora;
    var ayer = ahoraF.Date.AddDays(-1);
    var califF = new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db));
    var historial = new DailyPointsHistoryService(db, califF, new RelojDePantalla(ahoraF));
    var raiz = await db.GenealogyTree.AsNoTracking().OrderBy(g => g.Level).ThenBy(g => g.Id).Select(g => g.MemberId).FirstAsync();
    var nivelRaiz = await db.GenealogyTree.AsNoTracking().Where(g => g.MemberId == raiz).Select(g => g.Level).FirstAsync();
    var mediano = await db.GenealogyTree.AsNoTracking().Where(g => g.Level == nivelRaiz + 4).OrderBy(g => g.Id)
        .Select(g => g.MemberId).FirstAsync();

    async Task<string> Paso(string nombre, Func<Task<string>> correr)
    {
        db.ChangeTracker.Clear();
        viajes.N = 0;
        var w = Stopwatch.StartNew();
        string detalle;
        try { detalle = await correr(); }
        catch (Exception ex) { detalle = "ERROR " + ex.GetBaseException().Message; }
        w.Stop();
        Console.WriteLine($"{nombre,-44}{w.Elapsed.TotalSeconds,9:N2}s{viajes.N,10:N0}  {detalle}");
        return detalle;
    }

    Console.WriteLine($"{"Paso",-44}{"Tiempo",10}{"Viajes",10}  Resultado (foto del {ayer:dd-MMM-yyyy}, sin pagos)");
    await Paso("Foto del dia (armar y escribir)", async () =>
    {
        var r = await new CalculateDailyResidualHandler(db, new Reloj(ahoraF), new Usuario(), califF)
            .Handle(new CalculateDailyResidualCommand(ayer, SoloFoto: true), CancellationToken.None);
        var pagos = await db.DailyResidualEarnings.CountAsync(e => e.EarnedDate == ahoraF);
        return r.IsSuccess ? $"{r.Value!.RecordsCreated:N0} filas · pagos creados: {pagos}" : $"{r.ErrorCode} {r.Error}";
    });
    await Paso("  (filas en la tabla ese dia)", async () => $"{await db.DailyPointsSnapshots.CountAsync(s => s.SnapshotDate == ayer):N0}");
    if (args.Contains("--foto-desglose"))
    {
        // Las dos partes por separado: la calificacion de todos y la escritura sola (las mismas filas otra vez).
        await Paso("  desglose: calificacion de todos", async () =>
        {
            var ids = await db.MemberProfiles.AsNoTracking().Select(m => m.MemberId).ToListAsync();
            var entradas = await califF.GetQualificationInputsForManyAsync(ids);
            return $"{entradas.Count:N0} miembros";
        });
        await Paso("  desglose: cola de piernas", async () =>
        {
            await MLMConquerorGlobalEdition.Repository.Services.Teams.LegPointMaintenance.DrainAsync(db, lockTimeoutMs: 120_000);
            return "";
        });
        await Paso("  desglose: perfiles con estadisticas", async () =>
            $"{(await (from m in db.MemberProfiles.AsNoTracking()
                       join st in db.MemberStatistics.AsNoTracking() on m.MemberId equals st.MemberId into sts
                       from s in sts.DefaultIfEmpty()
                       select new { m.MemberId, m.MemberType, m.Status, Stat = s }).ToListAsync()).Count:N0}");
        await Paso("  desglose: membresias activas", async () =>
            $"{await db.MembershipSubscriptions.AsNoTracking().Where(x => !x.IsDeleted && x.SubscriptionStatus == MembershipStatus.Active).Select(x => new { x.MemberId, x.MembershipLevelId }).CountAsync():N0}");
        await Paso("  desglose: arboles (upline y sponsor)", async () =>
        {
            var a = await db.DualTeamTree.AsNoTracking().Where(d => d.ParentMemberId != null).Select(d => new { d.MemberId, d.ParentMemberId, d.Side }).ToListAsync();
            var b = await db.GenealogyTree.AsNoTracking().Where(g => g.ParentMemberId != null).Select(g => new { g.MemberId, g.ParentMemberId }).ToListAsync();
            return $"{a.Count:N0} + {b.Count:N0}";
        });
        var filas = await db.DailyPointsSnapshots.AsNoTracking().Where(s => s.SnapshotDate == ayer).ToListAsync();
        await Paso("  desglose: escritura sola (vaciar y cargar)", async () =>
        {
            await new DailyPointsSnapshotWriter(db).WriteAsync(ayer, filas);
            return $"{filas.Count:N0} filas";
        });
    }

    foreach (var (quien, miembro) in new[] { ("raiz", raiz), ("mediano", mediano) })
    {
        await Paso($"{quien} historial 45 dias (con fila de ahora)", async () =>
        {
            var h = await historial.GetHistoryAsync(miembro);
            return $"{h.Days.Count} dias · ahora: izq {h.Now?.LeftLegPoints:N0} der {h.Now?.RightLegPoints:N0}, rango {h.Now?.QualifiedRankName ?? "-"}";
        });
        await Paso($"{quien} selector de dias", async () => $"{(await historial.GetDaysAsync(miembro)).Count} dias");
        await Paso($"{quien} piernas del dia (stats)", async () =>
            (await historial.GetLegsAsync(miembro, ayer)) is { } p ? $"izq {p.Left:N0} der {p.Right:N0}" : "sin foto");
        var nodo = await new DualTreeNodeService(db).GetNodeAsync(miembro);
        await Paso($"{quien} arbol binario: foto sobre el nodo", async () =>
        {
            await historial.ApplyToDualTreeAsync(nodo, ayer);
            return $"puntos {nodo.Points:N0}, estado {nodo.StatusCode}";
        });
        var hijos = await db.GenealogyTree.AsNoTracking().Where(g => g.ParentMemberId == miembro)
            .Select(g => new MLMConquerorGlobalEdition.Repository.Services.Teams.EnrollmentVisualizerChildView { MemberId = g.MemberId })
            .ToListAsync();
        await Paso($"{quien} visualizador: foto sobre {hijos.Count:N0} hijos", async () =>
        {
            await historial.ApplyToVisualizerAsync(hijos, ayer);
            return $"{hijos.Sum(h => h.Points):N0} puntos de inscripcion";
        });
    }
}

// ── 6. Boost real por semana: quien cobra cada nivel ───────────────────────────────────────────
foreach (var semana in o.BoostSemanas)
{
    Console.WriteLine();
    var tipos = await db.CommissionTypes.AsNoTracking()
        .Where(t => t.IsActive && !t.IsPaidOnSignup && !t.ResidualBased && !t.IsSponsorBonus && t.TriggerOrder > 0)
        .ToDictionaryAsync(t => t.Id);
    var previas = await db.CommissionEarnings
        .Where(e => tipos.Keys.Contains(e.CommissionTypeId) && e.PeriodDate == semana).ToListAsync();
    if (previas.Count > 0)
    {
        Console.WriteLine($"Boost semana {semana:dd-MMM-yyyy}: {previas.Count} registros previos (logica anterior) por {previas.Sum(e => e.Amount):C}; se quitan dentro de la transaccion.");
        db.CommissionEarnings.RemoveRange(previas);
        await db.SaveChangesAsync();
    }
    var r3 = Stopwatch.StartNew();
    var boost = await new CalculateBoostBonusHandler(db, new Reloj(semana.AddDays(7).AddHours(1)), new Usuario())
        .Handle(new CalculateBoostBonusCommand(semana), CancellationToken.None);
    db.ChangeTracker.Clear();
    if (!boost.IsSuccess) { Console.WriteLine($"Boost semana {semana:dd-MMM}: {boost.ErrorCode} {boost.Error}"); continue; }
    var pagos = await db.CommissionEarnings.AsNoTracking()
        .Where(e => tipos.Keys.Contains(e.CommissionTypeId) && e.PeriodDate == semana).ToListAsync();
    var rangoDe = await db.MemberRankHistories.AsNoTracking()
        .Join(db.RankDefinitions.AsNoTracking(), h => h.RankDefinitionId, d => d.Id, (h, d) => new { h.MemberId, d.SortOrder })
        .GroupBy(x => x.MemberId).Select(g => new { g.Key, R = g.Max(x => x.SortOrder) }).ToDictionaryAsync(x => x.Key, x => x.R);
    Console.WriteLine($"Boost semana {semana:dd-MMM-yyyy}: {pagos.Sum(e => e.Amount):C} en {r3.Elapsed.TotalSeconds:N1} s.");
    foreach (var g in pagos.GroupBy(e => e.CommissionTypeId).OrderBy(g => tipos[g.Key].LifeTimeRank))
    {
        var quienes = g.Select(e => e.BeneficiaryMemberId).Distinct().ToList();
        var platinoOMas = quienes.Count(q => rangoDe.GetValueOrDefault(q) >= 3);
        Console.WriteLine($"  {tipos[g.Key].Name}: {quienes.Count} uplines, {g.Sum(e => e.Amount):C} " +
                          $"(1a mitad {g.Where(e => e.Status == CommissionEarningStatus.Pending).Sum(e => e.Amount):C}, " +
                          $"retenido {g.Where(e => e.Status == CommissionEarningStatus.OnHold).Sum(e => e.Amount):C})" +
                          (tipos[g.Key].LifeTimeRank == 2 ? $" · {platinoOMas} de ellos son Platinum o mas (antes no cobraban Gold)" : ""));
    }
    foreach (var motivo in boost.Value!.SkippedReasons.Where(m => m.Contains("paid on the higher level")).Take(3))
        Console.WriteLine($"  {motivo}");
    Console.WriteLine($"  Alcanzaron los dos niveles y cobran solo el alto: {boost.Value.SkippedReasons.Count(m => m.Contains("paid on the higher level"))}");
}

if (o.Guardar) { await tx.CommitAsync(); Console.WriteLine("\nCambios guardados en la base local."); }
else
{
    // Deshacer cientos de miles de filas tarda mas que el limite de SqlTransaction.Rollback: se manda el
    // ROLLBACK como comando sin limite de tiempo y se espera a que termine.
    db.Database.SetCommandTimeout(0);
    await db.Database.ExecuteSqlRawAsync("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;");
    Console.WriteLine("\nTransaccion deshecha: la base quedo como estaba.");
}
return errores.Count == 0 ? 0 : 1;

static CommissionEarning Primera(string beneficiario, CommissionType tipo, decimal monto, DateTime ahora) => new()
{
    BeneficiaryMemberId = beneficiario, CommissionTypeId = tipo.Id, Amount = monto, Status = CommissionEarningStatus.Pending,
    EarnedDate = ahora, PaymentDate = ahora, PeriodDate = ahora, Notes = "emulacion: primera mitad",
    CreatedBy = Actor, CreationDate = ahora, LastUpdateDate = ahora,
};

sealed record Opciones(int Fsb, int Boost, double Exito, double Tarde, int Semilla, int Rangos, bool Escala, bool Guardar, bool SinBase, DateTime[] BoostSemanas, bool Medir, bool MedirFsb)
{
    public static Opciones Leer(string[] a)
    {
        string? V(string n) { var i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        return new(int.Parse(V("--fsb") ?? "300"), int.Parse(V("--boost") ?? "60"),
            double.Parse(V("--exito") ?? "0.75", ci), double.Parse(V("--tarde") ?? "0.10", ci),
            int.Parse(V("--semilla") ?? "42"), int.Parse(V("--rangos") ?? "0"),
            a.Contains("--escala"), a.Contains("--guardar"), a.Contains("--sin-base"),
            (V("--boost-semanas") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => DateTime.Parse(x, ci).Date).ToArray(), a.Contains("--medir"), a.Contains("--medir-fsb"));
    }
}

sealed class Reloj(DateTime ahora) : IDateTimeProvider
{
    public DateTime Now => ahora;
    public DateTime UtcNow => HoraNuevaYork.AUtc(ahora);
    public DateTime Today => ahora.Date;
}

/// <summary>Cuenta los comandos que se mandan a la base: los viajes por proceso delatan los N+1.</summary>
sealed class Viajes : DbCommandInterceptor
{
    public int N;
    /// <summary>Con --sql-lentos se imprime cada consulta que tarda mas de 200 ms (para ver cual pesa).</summary>
    public bool Lentos;
    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand c, CommandExecutedEventData e, DbDataReader r, CancellationToken ct = default)
    {
        if (Lentos && e.Duration.TotalMilliseconds > 200)
        {
            var sql = c.CommandText.ReplaceLineEndings(" ");
            Console.WriteLine($"    [{e.Duration.TotalMilliseconds:N0} ms] {sql[..Math.Min(1500, sql.Length)]}");
        }
        return base.ReaderExecutedAsync(c, e, r, ct);
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    { Interlocked.Increment(ref N); return base.ReaderExecutingAsync(c, e, r, ct); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default)
    { Interlocked.Increment(ref N); return base.NonQueryExecutingAsync(c, e, r, ct); }
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r, CancellationToken ct = default)
    { Interlocked.Increment(ref N); return base.ScalarExecutingAsync(c, e, r, ct); }
}

/// <summary>El reloj de los servicios de pantalla (el de SharedKernel), fijo en el inicio de la medicion.</summary>
sealed class RelojDePantalla(DateTime ahora) : MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider
{
    public DateTime Now => ahora;
    public DateTime UtcNow => HoraNuevaYork.AUtc(ahora);
}

sealed class Usuario : ICurrentUserService
{
    public string UserId => "emulacion-recompra";
    public string MemberId => string.Empty;
    public bool IsAdmin => false;
}
