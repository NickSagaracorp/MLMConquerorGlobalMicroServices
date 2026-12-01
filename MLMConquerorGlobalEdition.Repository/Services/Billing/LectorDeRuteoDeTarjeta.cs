using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.Repository.Services.Billing;

/// <summary>Quién rutea los cobros con tarjeta, según el admin (GlobalParameters <c>Billing.CardRouting</c>).</summary>
public interface ILectorDeRuteoDeTarjeta
{
    Task<ModoDeRuteoDeTarjeta> LeerAsync(CancellationToken ct = default);
}

/// <summary>
/// Lee <see cref="RuteoDeTarjeta.Clave"/> con caché corta compartida (el admin la borra al guardar). Si la base o
/// la caché no responden, devuelve <see cref="RuteoDeTarjeta.PorDefecto"/> (Spreedly) y lo deja en el log: el
/// modo por defecto es el que decidió el negocio, y el motor propio solo se usa si alguien lo pidió de forma
/// explícita y legible.
/// </summary>
public sealed class LectorDeRuteoDeTarjeta : ILectorDeRuteoDeTarjeta
{
    private readonly AppDbContext                    _db;
    private readonly ICacheService?                  _cache;
    private readonly ILogger<LectorDeRuteoDeTarjeta> _logger;

    public LectorDeRuteoDeTarjeta(AppDbContext db, ILogger<LectorDeRuteoDeTarjeta> logger, ICacheService? cache = null)
    {
        _db     = db;
        _logger = logger;
        _cache  = cache;
    }

    public async Task<ModoDeRuteoDeTarjeta> LeerAsync(CancellationToken ct = default)
    {
        try
        {
            var valor = _cache is null ? null : await _cache.GetAsync<string>(CacheKeys.BillingCardRouting, ct);

            if (valor is null)
            {
                // Sin fila se guarda "" en la caché: así tampoco se vuelve a la base en cada cobro.
                valor = await _db.GlobalParameters.AsNoTracking()
                    .Where(p => p.Key == RuteoDeTarjeta.Clave)
                    .Select(p => p.Value)
                    .FirstOrDefaultAsync(ct) ?? string.Empty;
                if (_cache is not null)
                    await _cache.SetAsync(CacheKeys.BillingCardRouting, valor, CacheKeys.BillingCardRoutingTtl, ct);
            }

            return RuteoDeTarjeta.Desde(valor);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "No se pudo leer {Clave}: los cobros con tarjeta van por Spreedly (modo por defecto).",
                RuteoDeTarjeta.Clave);
            return RuteoDeTarjeta.PorDefecto;
        }
    }
}
