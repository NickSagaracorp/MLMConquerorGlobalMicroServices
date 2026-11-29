using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Candado de un calculo de comisiones (sp_getapplock de sesion): dos corridas del mismo bono a la vez (el job de
/// Hangfire y el endpoint manual, o dos instancias del servicio) no pueden pagar dos veces ni pisarse la tabla de carga
/// de la foto diaria. La segunda no espera: sale enseguida y quien la lanzo decide (el job la reintenta).
/// </summary>
/// <remarks>
/// Es de sesion, no de transaccion: el calculo abre y cierra sus propias transacciones (la foto diaria entra con SWITCH
/// en la suya). La conexion queda abierta mientras dura el candado (EF cuenta las aperturas, asi que las aperturas y
/// cierres internos no la cierran) y se suelta en <see cref="DisposeAsync"/>; si el proceso muere, SQL Server lo suelta
/// al cerrarse la sesion. Fuera de SQL Server (pruebas en memoria) no hay candado.
/// </remarks>
public sealed class CandadoDeCalculo : IAsyncDisposable
{
    private readonly AppDbContext? _db;
    private readonly string _recurso;

    private CandadoDeCalculo(AppDbContext? db, string recurso)
    {
        _db = db;
        _recurso = recurso;
    }

    /// <summary>El nombre del candado de un bono: uno por bono, no por periodo (un bono no corre dos periodos a la vez).</summary>
    public static string Recurso(string bono) => $"comisiones:{bono}";

    /// <summary>Toma el candado sin esperar; null si otra corrida lo tiene.</summary>
    public static async Task<CandadoDeCalculo?> TomarAsync(AppDbContext db, string bono, CancellationToken ct = default)
    {
        var recurso = Recurso(bono);
        if (!db.Database.IsSqlServer()) return new CandadoDeCalculo(null, recurso);

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var r = await db.Database.SqlQuery<int>(
                    $"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {recurso}, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @r AS [Value]")
                .ToListAsync(ct);
            if (r.Count == 1 && r[0] >= 0) return new CandadoDeCalculo(db, recurso);
        }
        catch
        {
            await db.Database.CloseConnectionAsync();
            throw;
        }

        await db.Database.CloseConnectionAsync();
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is null) return;
        try
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"IF APPLOCK_MODE(N'public', {_recurso}, N'Session') <> N'NoLock' EXEC sp_releaseapplock @Resource = {_recurso}, @LockOwner = 'Session';",
                CancellationToken.None);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }
}
