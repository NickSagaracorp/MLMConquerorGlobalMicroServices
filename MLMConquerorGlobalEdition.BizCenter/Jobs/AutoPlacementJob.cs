using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.BizCenter.Jobs;

/// <summary>
/// HangFire recurring job — runs every 6 hours.
/// Auto-places ambassadors who have not received a manual placement
/// and whose 30-day placement window has elapsed.
///
/// Logic:
///   5.2.a  Sponsor has no children          → place on LEFT
///   5.2.b  Sponsor has only left child      → place on RIGHT
///   5.2.c  Sponsor has both children        → place on deepest available node
///          on the same side as the sponsor's position in their own upline.
///
/// Ghost points are NOT transferred on placement.
/// </summary>
[Queue("bizcenter")]
public class AutoPlacementJob
{
    // El plazo de colocacion manual vive en ReglasDelAlta (lo comparte PlaceMemberHandler de SignupAPI).
    private const int PlacementWindowDays = ReglasDelAlta.PlazoDeColocacionDias;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AutoPlacementJob> _logger;

    public AutoPlacementJob(
        IServiceScopeFactory      scopeFactory,
        ILogger<AutoPlacementJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger       = logger;
    }

    public Task ExecuteAsync() => ExecuteAsync(ignoreWindow: false);

    /// <summary>
    /// <paramref name="ignoreWindow"/> = true bypasses the 30-day placement window —
    /// used by the admin "force run" endpoint to backfill placements for newly
    /// signed-up members who don't yet exist in the dual tree.
    /// </summary>
    public async Task<int> ExecuteAsync(bool ignoreWindow)
    {
        using var scope = _scopeFactory.CreateScope();
        var db        = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clock     = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        var placement = scope.ServiceProvider.GetRequiredService<IPlacementService>();
        var now       = clock.Now;

        // Members whose placement window has expired and are still unplaced
        var windowCutoff = now.AddDays(-PlacementWindowDays);

        // Los pendientes salen de un unico sitio (PendingPlacements): sin nodo, o raiz provisional con
        // equipo cuyo patrocinador ya esta en el binario (mismo plazo y mismas reglas), por fecha de alta.
        var unplaced = await PendingPlacements.Query(db, ignoreWindow ? null : windowCutoff).ToListAsync();

        if (unplaced.Count == 0)
        {
            _logger.LogInformation("AutoPlacementJob: no unplaced members found at {Now}", now);
            return 0;
        }

        // Single placement authority: deepest-chain spillover, idempotent + concurrency-safe.
        // PlaceBulkAsync coloca de uno en uno bajo el candado del hueco (DualTeamGate), con su
        // transaccion y su subida de puntos por miembro; ya no guarda estado en memoria entre miembros.
        var pairs = unplaced.Select(m => (m.MemberId, m.SponsorMemberId)).ToList();
        var result = await placement.PlaceBulkAsync(pairs);

        if (!result.IsSuccess)
        {
            _logger.LogError("AutoPlacementJob: bulk placement failed: {Error}", result.Error);
            return 0;
        }

        _logger.LogInformation(
            "AutoPlacementJob completed at {Now}. Placed: {Placed}, Skipped: {Skipped}, Failed: {Failed}",
            now, result.Value!.Placed, result.Value.Skipped, result.Value.Failed);
        return result.Value.Placed;
    }
}
