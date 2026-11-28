using Hangfire;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.Billing.Jobs;

/// <summary>
/// Cada hora: libera las segundas mitades retenidas cuya recompra ya entro (por si el disparador no
/// corrio) y cancela las que pasaron los 14 dias de gracia sin recompra (plan p. 4 y 8).
/// </summary>
[Queue("billing")]
public class RebillHoldSweepJob
{
    private readonly AppDbContext _db;
    private readonly IDateTimeProvider _dateTime;
    private readonly ILogger<RebillHoldSweepJob> _logger;

    public RebillHoldSweepJob(AppDbContext db, IDateTimeProvider dateTime, ILogger<RebillHoldSweepJob> logger)
    {
        _db = db;
        _dateTime = dateTime;
        _logger = logger;
    }

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task ExecuteAsync(CancellationToken ct = default)
    {
        var r = await new RebillHoldResolver(_db).ResolveAsync(_dateTime.Now, actor: "rebill-sweep", ct: ct);
        _logger.LogInformation(
            "RebillHoldSweepJob: {Released} liberadas ({ReleasedAmount:N2}), {Expired} vencidas ({ExpiredAmount:N2}), {Waiting} esperando.",
            r.Released, r.ReleasedAmount, r.Expired, r.ExpiredAmount, r.StillWaiting);
    }
}
