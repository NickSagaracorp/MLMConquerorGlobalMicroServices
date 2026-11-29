using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.Repository.Interceptors;

/// <summary>
/// Al guardar, los cambios de suscripciones hacia o desde Active encolan los deltas de calificados
/// (QualifiedTeamDeltas) y los puntos del producto (MembershipPointsDeltas). Va en AppDbContext.OnConfiguring, como StatusHistoryInterceptor, para que ningun anfitrion lo
/// olvide. Hora de Nueva York (HoraNuevaYork.Ahora).
/// Las lecturas de MembershipPointsDeltas son asincronas; el SaveChanges sincrono (que casi nadie
/// usa) las espera en el acto. Es aceptable porque toda la cadena (MembershipPointsDeltas,
/// MemberPointsLocks y EF) espera con ConfigureAwait(false), asi que nada vuelve al contexto de sincronizacion bloqueado.
/// </summary>
public sealed class QualifiedTeamCountsInterceptor : SaveChangesInterceptor
{
    private readonly Func<DateTime> _now;

    public QualifiedTeamCountsInterceptor(Func<DateTime>? now = null) => _now = now ?? (() => HoraNuevaYork.Ahora);

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context) RecordAsync(context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) await RecordAsync(context, cancellationToken).ConfigureAwait(false);
        return await base.SavingChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    // Los candados de sesion por miembro se sueltan tras la confirmacion de EF, o si
    // el guardado falla o se cancela (MemberPointsLocks).
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData.Context is { } context)
        {
            MembershipPointsDeltas.Saved(context);
            MemberPointsLocks.Release(context);
        }
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            MembershipPointsDeltas.Saved(context);
            await MemberPointsLocks.ReleaseAsync(context).ConfigureAwait(false);
        }
        return await base.SavedChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context is { } context) MemberPointsLocks.Release(context);
        base.SaveChangesFailed(eventData);
    }

    public override async Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) await MemberPointsLocks.ReleaseAsync(context).ConfigureAwait(false);
        await base.SaveChangesFailedAsync(eventData, cancellationToken).ConfigureAwait(false);
    }

    public override void SaveChangesCanceled(DbContextEventData eventData)
    {
        if (eventData.Context is { } context) MemberPointsLocks.Release(context);
        base.SaveChangesCanceled(eventData);
    }

    public override async Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context) await MemberPointsLocks.ReleaseAsync(context).ConfigureAwait(false);
        await base.SaveChangesCanceledAsync(eventData, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Primero los puntos (cambian PersonalPoints y encolan), despues los calificados.</summary>
    private async Task RecordAsync(DbContext context, CancellationToken ct)
    {
        var ahora = _now();
        try
        {
            await MembershipPointsDeltas.RecordAsync(context, ahora, ct).ConfigureAwait(false);
            await QualifiedTeamDeltas.RecordAsync(context, ahora, ct).ConfigureAwait(false);
        }
        catch
        {
            // El guardado no llega a empezar: ni SavedChanges ni SaveChangesFailed sueltan los candados.
            await MemberPointsLocks.ReleaseAsync(context).ConfigureAwait(false);
            throw;
        }
    }
}
