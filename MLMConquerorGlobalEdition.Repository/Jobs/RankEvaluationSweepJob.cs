using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.Repository.Jobs;

/// <summary>
/// Job recurrente de Hangfire, cada noche a las 03:30 hora de Nueva York (cola "rank", solo la escucha RankEngine).
///
/// Red de seguridad en tres pasos:
///   Fase 1 — re-evalua a los miembros con entradas sin procesar (incluidas las agotadas) de las ultimas
///            <see cref="VentanaDeRecuperacionHoras"/> horas que la cola de cada 5 minutos no pudo cerrar.
///   Expiradas — las entradas agotadas (<see cref="ProcessRankQueueJob.MaxRetries"/> intentos) mas viejas que esa
///            ventana se marcan como expiradas y se registran: antes quedaban pendientes para siempre.
///   Fase 2 — barrido completo de los ambassadors activos, con o sin entradas en la cola.
///
/// Idempotente: evaluar dos veces no duplica (solo asciende por encima del rango de por vida).
/// Vive en Repository por la misma razon que <see cref="ProcessRankQueueJob"/>: todos los planificadores de Hangfire deben
/// poder cargar su tipo.
/// </summary>
[Queue("rank")]
public class RankEvaluationSweepJob
{
    public const string JobSource = "RankEvaluationSweepJob";

    /// <summary>Horas hacia atras que mira la fase 1; lo agotado mas viejo se marca como expirado.</summary>
    public const int VentanaDeRecuperacionHoras = 48;

    /// <summary>ProcessedBy de una entrada agotada que vencio sin poder evaluarse.</summary>
    public const string ProcessedByExpirada = "Expirada (RankEvaluationSweepJob)";

    private readonly IEvaluadorDeRango                  _evaluador;
    private readonly AppDbContext                       _db;
    private readonly ILogger<RankEvaluationSweepJob>    _logger;

    public RankEvaluationSweepJob(IEvaluadorDeRango evaluador, AppDbContext db, ILogger<RankEvaluationSweepJob> logger)
    {
        _evaluador = evaluador;
        _db        = db;
        _logger    = logger;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("{Job}: starting at {Now}.", JobSource, HoraNuevaYork.Ahora);

        // La evaluacion lee las piernas del binario (RankQualificationService).
        // El barrido evalua a todos los embajadores: vacia la cola ENTERA antes, con la misma espera de candado que las
        // comisiones. Si no puede (arbol ocupado mas de 120 s), falla y Hangfire lo reintenta: evaluar con piernas
        // atrasadas podria dejar sin ascenso a quien ya lo tiene.
        var aplicados = await LegPointMaintenance.DrainAsync(_db, ct: ct, lockTimeoutMs: 120_000, logger: _logger);
        if (aplicados > 0)
            _logger.LogInformation("{Job}: {Count} deltas de pierna aplicados antes de evaluar.", JobSource, aplicados);

        // ── Fase 1: entradas perdidas o agotadas de la ventana ───────────────
        var cutoff = HoraNuevaYork.Ahora.AddHours(-VentanaDeRecuperacionHoras);

        var stuckMemberIds = await _db.RankEvaluationQueue
            .AsNoTracking()
            .Where(e => !e.IsProcessed && e.TriggerDate >= cutoff)
            .Select(e => e.EvaluateMemberId)
            .Distinct()
            .ToListAsync(ct);

        if (stuckMemberIds.Count > 0)
        {
            _logger.LogInformation(
                "{Job}: Phase 1 — recovering {Count} members with unprocessed queue entries.",
                JobSource, stuckMemberIds.Count);

            var phase1Promoted = 0;
            var phase1Failed = 0;

            foreach (var memberId in stuckMemberIds)
            {
                try
                {
                    var subio = await _evaluador.EvaluarAsync(memberId, ct);

                    // Sus entradas pendientes quedan cerradas por el barrido.
                    var pending = await _db.RankEvaluationQueue
                        .Where(e => !e.IsProcessed && e.EvaluateMemberId == memberId)
                        .ToListAsync(ct);

                    var now = HoraNuevaYork.Ahora;
                    foreach (var entry in pending)
                    {
                        entry.IsProcessed  = true;
                        entry.ProcessedAt  = now;
                        entry.ProcessedBy  = JobSource;
                        entry.ErrorMessage = null;
                    }
                    await _db.SaveChangesAsync(ct);

                    if (subio) phase1Promoted++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    phase1Failed++;
                    _db.ChangeTracker.Clear();
                    _logger.LogError(ex, "{Job}: Phase 1 error evaluating member {MemberId}.", JobSource, memberId);
                }
            }

            _logger.LogInformation(
                "{Job}: Phase 1 complete — {Promoted} promoted, {Failed} errors.",
                JobSource, phase1Promoted, phase1Failed);
        }

        // ── Agotadas fuera de la ventana: se marcan como expiradas ────────────
        await MarcarAgotadasVencidasAsync(_db, HoraNuevaYork.Ahora, _logger, ct);

        // ── Fase 2: todos los ambassadors activos ────────────────────────────
        var memberIds = await _db.MemberProfiles
            .AsNoTracking()
            .Where(m => m.Status == MemberAccountStatus.Active
                     && m.MemberType == MemberType.Ambassador)
            .Select(m => m.MemberId)
            .ToListAsync(ct);

        _logger.LogInformation("{Job}: Phase 2 — evaluating {Count} active ambassadors.", JobSource, memberIds.Count);

        var promoted = 0;
        var failed   = 0;

        foreach (var memberId in memberIds)
        {
            try
            {
                if (await _evaluador.EvaluarAsync(memberId, ct))
                    promoted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _logger.LogError(ex, "{Job}: Phase 2 error evaluating member {MemberId}.", JobSource, memberId);
            }
        }

        _logger.LogInformation(
            "{Job}: Phase 2 complete — {Promoted} promoted, {Failed} errors.",
            JobSource, promoted, failed);
    }

    /// <summary>
    /// Marca como procesadas (expiradas) las entradas pendientes que agotaron sus intentos y son mas viejas que la ventana
    /// de la fase 1: ninguna pasada volvia a mirarlas y quedaban pendientes para siempre. Conserva el ultimo error con el
    /// prefijo «EXPIRADA», las firma con <see cref="ProcessedByExpirada"/> y registra cuantas y de cuantos miembros.
    /// Por tandas de 2.000 (lee por el indice (IsProcessed, TriggerDate)). Devuelve cuantas marco.
    /// </summary>
    public static async Task<int> MarcarAgotadasVencidasAsync(AppDbContext db, DateTime ahora, ILogger logger, CancellationToken ct = default)
    {
        const int tanda = 2_000;
        const string prefijo = "EXPIRADA: ";
        var cutoff = ahora.AddHours(-VentanaDeRecuperacionHoras);
        var total = 0;
        var miembros = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            var vencidas = await db.RankEvaluationQueue
                .Where(e => !e.IsProcessed && e.TriggerDate < cutoff && e.RetryCount >= ProcessRankQueueJob.MaxRetries)
                .OrderBy(e => e.TriggerDate)
                .Take(tanda)
                .ToListAsync(ct);
            if (vencidas.Count == 0) break;

            foreach (var e in vencidas)
            {
                var error = prefijo + (e.ErrorMessage ?? "sin mensaje");
                e.IsProcessed  = true;
                e.ProcessedAt  = ahora;
                e.ProcessedBy  = ProcessedByExpirada;
                e.ErrorMessage = error.Length > 1000 ? error[..1000] : error;
                miembros.Add(e.EvaluateMemberId);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += vencidas.Count;
            if (vencidas.Count < tanda) break;
        }

        if (total > 0)
            logger.LogWarning(
                "{Job}: {Count} entradas de la cola de rango agotadas ({Max} intentos) y con mas de {Horas} h se marcan como expiradas ({Members} miembros; ejemplos: {Ejemplos}). La fase 2 vuelve a evaluar a los ambassadors activos; revisar ErrorMessage.",
                JobSource, total, ProcessRankQueueJob.MaxRetries, VentanaDeRecuperacionHoras, miembros.Count,
                string.Join(", ", miembros.Take(10)));
        return total;
    }
}
