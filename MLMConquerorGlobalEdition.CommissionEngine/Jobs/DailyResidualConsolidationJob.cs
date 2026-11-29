using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>
/// HangFire recurring job — los lunes a las 03:00 hora de Nueva York (despues del residual del domingo, 00:30),
/// queue "commissions".
///
/// For each member with pending DailyResidualEarning rows (set-based: one grouped query, then batches
/// of members with a bulk insert of their credits and a single UPDATE of their rows):
///   - If the sum &gt;= DailyResidualConsolidationMinimum (from GlobalParameters):
///     → mark those rows Paid, set ConsolidatedIntoCommissionEarningId,
///       PaymentDate, CommentedBy, and PaymentComment;
///       and create one CommissionEarning credit row.
///   - Below the minimum → leave pending for the next Monday.
///
/// Idempotent: only processes Pending rows; Paid rows are excluded.
/// </summary>
[Queue("commissions")]
public class DailyResidualConsolidationJob
{
    private const string ConsolidationMinimumKey = "DailyResidualConsolidationMinimum";
    private const decimal DefaultMinimum = 100m;
    private const string Actor = "weekly-consolidation";

    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ILogger<DailyResidualConsolidationJob> _logger;

    public DailyResidualConsolidationJob(
        AppDbContext db,
        IDateTimeProvider dateTime,
        ILogger<DailyResidualConsolidationJob> logger)
    {
        _db       = db;
        _dateTime = dateTime;
        _logger   = logger;
    }

    // Miembros por tanda: una insercion por lotes de sus creditos y una sola actualizacion de sus filas.
    private const int ChunkSize = 5_000;

    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var now = _dateTime.Now;
        _logger.LogInformation("DailyResidualConsolidationJob: starting at {Time}.", now);

        var minimum = await GetConsolidationMinimumAsync(ct);

        // Corte: solo las filas pendientes que existen al empezar. Lo que el residual escriba mientras
        // corre queda para el lunes siguiente, y la suma de cada miembro coincide con lo que se marca.
        var cutoff = await _db.DailyResidualEarnings.AsNoTracking()
            .Where(e => e.Status == CommissionEarningStatus.Pending)
            .MaxAsync(e => (long?)e.Id, ct);
        if (cutoff is null)
        {
            _logger.LogInformation("DailyResidualConsolidationJob: no pending rows.");
            return;
        }

        // Total y cantidad por miembro en una sola consulta agrupada (antes una consulta por miembro).
        var totals = await _db.DailyResidualEarnings.AsNoTracking()
            .Where(e => e.Status == CommissionEarningStatus.Pending && e.Id <= cutoff)
            .GroupBy(e => e.BeneficiaryMemberId)
            .Select(g => new { MemberId = g.Key, Total = g.Sum(e => e.Amount), Rows = g.Count() })
            .ToListAsync(ct);

        var due = totals.Where(t => t.Total >= minimum).ToList();
        int skipped = totals.Count - due.Count, consolidated = 0, failed = 0;

        // El tipo del credito solo hace falta si hay algo que consolidar; sin ningun DTR falla con un mensaje claro.
        var dailyResidualTypeId = due.Count > 0 ? await GetDailyResidualCommissionTypeIdAsync(ct) : 0;

        _logger.LogInformation(
            "DailyResidualConsolidationJob: {Count} members with pending rows, {Due} at or above the minimum.",
            totals.Count, due.Count);

        foreach (var chunk in due.Chunk(ChunkSize))
        {
            var credits = chunk.Select(t => new CommissionEarning
            {
                BeneficiaryMemberId = t.MemberId,
                CommissionTypeId    = dailyResidualTypeId,
                Amount              = t.Total,
                Status              = CommissionEarningStatus.Pending,
                EarnedDate          = now,
                PaymentDate         = now,
                IsManualEntry       = false,
                Notes               = $"Weekly Daily Residual consolidation — {t.Rows} rows, total {t.Total:C}.",
                CreatedBy           = Actor,
                CreationDate        = now,
                LastUpdateDate      = now
            }).ToList();

            var ownTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;
            try
            {
                await InsertCreditsAsync(credits, ct);
                await MarkPaidAsync(credits, cutoff.Value, now, ct);
                if (ownTransaction is not null) await ownTransaction.CommitAsync(ct);
                consolidated += credits.Count;
            }
            catch (Exception ex)
            {
                if (ownTransaction is not null) await ownTransaction.RollbackAsync(ct);
                failed += credits.Count;
                _logger.LogError(ex,
                    "DailyResidualConsolidationJob: error consolidating a batch of {Count} members; they stay pending.",
                    credits.Count);
            }
            finally
            {
                if (!_db.Database.IsRelational())
                    foreach (var c in credits) _db.Entry(c).State = EntityState.Detached;
                if (ownTransaction is not null) await ownTransaction.DisposeAsync();
            }
        }

        _logger.LogInformation(
            "DailyResidualConsolidationJob: completed — consolidated={Consolidated}, skipped={Skipped}, failed={Failed}.",
            consolidated, skipped, failed);

        // Las tandas que fallaron quedan Pending; el job falla para que Hangfire lo reintente (solo toca Pending) y el
        // error quede a la vista en el panel, en vez de terminar "bien".
        if (failed > 0)
            throw new InvalidOperationException(
                $"DailyResidualConsolidationJob: {failed} member(s) could not be consolidated; their rows stay pending.");
    }

    /// <summary>
    /// Inserta los creditos de la tanda. En SQL Server con SqlBulkCopy dentro de la transaccion en curso
    /// (de a 42 filas por viaje con SaveChanges era lo que mas tardaba); en memoria (pruebas), con SaveChanges.
    /// </summary>
    private async Task InsertCreditsAsync(List<CommissionEarning> credits, CancellationToken ct)
    {
        if (!_db.Database.IsRelational())
        {
            _db.CommissionEarnings.AddRange(credits);
            await _db.SaveChangesAsync(ct);
            return;
        }

        var entity = _db.Model.FindEntityType(typeof(CommissionEarning))!;
        var props = entity.GetProperties()
            .Where(p => p.PropertyInfo is not null && p.ValueGenerated != ValueGenerated.OnAddOrUpdate)
            .ToList();
        var table = new System.Data.DataTable();
        foreach (var p in props)
        {
            var type = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
            table.Columns.Add(p.GetColumnName(), type.IsEnum ? Enum.GetUnderlyingType(type) : type);
        }
        foreach (var c in credits)
        {
            var row = table.NewRow();
            for (var i = 0; i < props.Count; i++)
            {
                var v = props[i].PropertyInfo!.GetValue(c);
                row[i] = v is null ? DBNull.Value : v is Enum ? Convert.ChangeType(v, Enum.GetUnderlyingType(v.GetType())) : v;
            }
            table.Rows.Add(row);
        }

        var connection = (Microsoft.Data.SqlClient.SqlConnection)_db.Database.GetDbConnection();
        var transaction = (Microsoft.Data.SqlClient.SqlTransaction?)_db.Database.CurrentTransaction?.GetDbTransaction();
        using var copy = new Microsoft.Data.SqlClient.SqlBulkCopy(
            connection, Microsoft.Data.SqlClient.SqlBulkCopyOptions.CheckConstraints, transaction)
        {
            DestinationTableName = entity.GetTableName()!,
            BatchSize            = ChunkSize,
            BulkCopyTimeout      = 0
        };
        foreach (System.Data.DataColumn col in table.Columns) copy.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        await copy.WriteToServerAsync(table, ct);
    }

    /// <summary>
    /// Marca Paid las filas pendientes (hasta el corte) de los miembros de la tanda y las liga a su credito.
    /// En SQL Server es un solo UPDATE con el mapa miembro → credito en JSON; en memoria (pruebas), fila a fila.
    /// </summary>
    private async Task MarkPaidAsync(List<CommissionEarning> credits, long cutoff, DateTime now, CancellationToken ct)
    {
        const string comment = " by the weekly daily-residual consolidation job";

        if (_db.Database.IsRelational())
        {
            var map = System.Text.Json.JsonSerializer.Serialize(
                credits.Select(c => new { m = c.BeneficiaryMemberId, e = c.Id }));
            await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE d SET
    d.Status = {(int)CommissionEarningStatus.Paid},
    d.ConsolidatedIntoCommissionEarningId = j.e,
    d.PaymentDate = {now},
    d.CommentedBy = {Actor},
    d.PaymentComment = N'Consolidated into CommissionEarning #' + j.e + {comment}
FROM DailyResidualEarnings d
JOIN OPENJSON({map}) WITH (m nvarchar(100) '$.m', e nvarchar(100) '$.e') j ON d.BeneficiaryMemberId = j.m
WHERE d.Status = {(int)CommissionEarningStatus.Pending} AND d.Id <= {cutoff};", ct);
            return;
        }

        var byMember = credits.ToDictionary(c => c.BeneficiaryMemberId, c => c.Id, StringComparer.Ordinal);
        var members  = byMember.Keys.ToList();
        var rows = await _db.DailyResidualEarnings
            .Where(e => e.Status == CommissionEarningStatus.Pending && e.Id <= cutoff && members.Contains(e.BeneficiaryMemberId))
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            var id = byMember[row.BeneficiaryMemberId];
            row.Status = CommissionEarningStatus.Paid;
            row.ConsolidatedIntoCommissionEarningId = id;
            row.PaymentDate    = now;
            row.CommentedBy    = Actor;
            row.PaymentComment = $"Consolidated into CommissionEarning #{id}{comment}";
        }
        await _db.SaveChangesAsync(ct);
    }

    private async Task<decimal> GetConsolidationMinimumAsync(CancellationToken ct)
    {
        var param = await _db.GlobalParameters
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Key == ConsolidationMinimumKey, ct);

        if (param is not null && decimal.TryParse(param.Value, out var parsed))
            return parsed;

        return DefaultMinimum;
    }

    /// <summary>El tipo DTR con que se acredita lo consolidado (una sola regla con Billing: TiposDelResidual).</summary>
    private Task<int> GetDailyResidualCommissionTypeIdAsync(CancellationToken ct)
        => MLMConquerorGlobalEdition.Repository.Services.Commissions.TiposDelResidual.TipoDeConsolidacionAsync(_db, ct);
}
