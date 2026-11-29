using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.Repository.Jobs;

/// <summary>
/// Job recurrente de Hangfire, cada 5 minutos (cola "rank", solo la escucha RankEngine).
///
/// Toma las entradas pendientes de <see cref="Domain.Entities.Rank.RankEvaluationQueue"/> (altas, colocaciones, cambios de
/// membresia, deltas de estadisticas y piernas que cruzan un umbral), evalua una vez a cada miembro y marca sus entradas.
/// Una entrada que falla <see cref="MaxRetries"/> veces queda para la fase 1 del barrido nocturno
/// (<see cref="RankEvaluationSweepJob"/>), que tambien marca como expiradas las agotadas de mas de 48 h.
///
/// Vive en Repository A PROPOSITO, como <see cref="ApplyMemberStatisticDeltasJob"/>: el planificador de trabajos
/// recurrentes de Hangfire corre en el servidor de CADA servicio y debe cargar el tipo del trabajo para programarlo. En el
/// ensamblado de RankEngine, los demas servicios no podian resolverlo (JobLoadException), y a los 5 intentos el trabajo
/// quedaba envenenado (NextExecution vacio) y la cola de rango dejaba de avanzar. Se ejecuta solo en RankEngine porque se
/// encola en "rank" y es el unico servidor que escucha esa cola; la evaluacion llega por <see cref="IEvaluadorDeRango"/>.
/// </summary>
[Queue("rank")]
public class ProcessRankQueueJob
{
    public const int MaxRetries   = 3;
    public const int BatchSize    = 200;
    public const string JobSource = "ProcessRankQueueJob";

    private readonly IEvaluadorDeRango             _evaluador;
    private readonly AppDbContext                  _db;
    private readonly ILogger<ProcessRankQueueJob>  _logger;

    public ProcessRankQueueJob(IEvaluadorDeRango evaluador, AppDbContext db, ILogger<ProcessRankQueueJob> logger)
    {
        _evaluador = evaluador;
        _db        = db;
        _logger    = logger;
    }

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        // La tanda siguiente: pendientes que aun se pueden reintentar, de la mas vieja a la mas nueva.
        var entries = await _db.RankEvaluationQueue
            .Where(e => !e.IsProcessed && e.RetryCount < MaxRetries)
            .OrderBy(e => e.TriggerDate)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (entries.Count == 0)
            return;

        // La evaluacion lee las piernas del binario (RankQualificationService). Se vacia antes, acotado a
        // 5 tandas para no retrasar la cola de rango. Si el arbol esta ocupado por un movimiento, se evalua con lo
        // aplicado: el vaciado de cada minuto y la siguiente pasada lo ponen al dia.
        try
        {
            await LegPointMaintenance.DrainAsync(_db, maxBatches: 5, ct: ct, logger: _logger);
        }
        catch (DualTeamBusyException ex)
        {
            _logger.LogWarning(ex, "{Job}: piernas sin vaciar, el arbol binario esta ocupado; se evalua con lo aplicado.", JobSource);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == -2)
        {
            // Una tanda que agota el tiempo del comando se deshace entera (los deltas vuelven a
            // la cola); como con el arbol ocupado, se evalua con lo aplicado y el vaciado de cada minuto lo pone al dia.
            _logger.LogWarning(ex, "{Job}: piernas sin vaciar, el vaciado agoto su tiempo; se evalua con lo aplicado.", JobSource);
        }

        _logger.LogInformation("{Job}: processing {Count} queue entries.", JobSource, entries.Count);

        var promoted = 0;
        var unchanged = 0;
        var failed = 0;

        // Cada miembro se evalua una sola vez por pasada.
        foreach (var memberEntries in entries.GroupBy(e => e.EvaluateMemberId))
        {
            var memberId = memberEntries.Key;
            try
            {
                var subio = await _evaluador.EvaluarAsync(memberId, ct);

                var now = HoraNuevaYork.Ahora;
                foreach (var entry in memberEntries)
                {
                    entry.IsProcessed  = true;
                    entry.ProcessedAt  = now;
                    entry.ProcessedBy  = JobSource;
                    entry.ErrorMessage = null;
                }

                if (subio) promoted++;
                else unchanged++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                var errorMsg = ex.Message.Length > 900 ? ex.Message[..900] : ex.Message;

                foreach (var entry in memberEntries)
                {
                    entry.RetryCount++;
                    entry.ErrorMessage = errorMsg;
                    entry.ProcessedBy  = JobSource;
                }

                _logger.LogError(ex,
                    "{Job}: error evaluating rank for member {MemberId} (retry {Retry}/{Max}).",
                    JobSource, memberId, memberEntries.Max(e => e.RetryCount), MaxRetries);
            }
        }

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "{Job}: done — {Promoted} promoted, {Unchanged} unchanged, {Failed} failed.",
            JobSource, promoted, unchanged, failed);
    }
}
