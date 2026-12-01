using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.Repository.Services.Signup;

/// <summary>Los interruptores de pago del alta que se fijan en el admin (GlobalParameters Signup.*).</summary>
public interface ILectorDePagosDelAlta
{
    Task<InterruptoresDePagoDelAlta> LeerAsync(CancellationToken ct = default);
}

/// <summary>
/// Lee los tres GlobalParameters de una vez, con caché corta compartida (el admin la borra al guardar). Falla
/// cerrado: si la base no responde, todo apagado (el alta sigue con token y cripto) y queda en el log.
/// </summary>
public sealed class LectorDePagosDelAlta : ILectorDePagosDelAlta
{
    private readonly AppDbContext                  _db;
    private readonly ICacheService?                _cache;
    private readonly ILogger<LectorDePagosDelAlta> _logger;

    public LectorDePagosDelAlta(AppDbContext db, ILogger<LectorDePagosDelAlta> logger, ICacheService? cache = null)
    {
        _db     = db;
        _logger = logger;
        _cache  = cache;
    }

    public async Task<InterruptoresDePagoDelAlta> LeerAsync(CancellationToken ct = default)
    {
        try
        {
            var valores = _cache is null ? null
                : await _cache.GetAsync<Dictionary<string, string?>>(CacheKeys.SignupPaymentSwitches, ct);

            if (valores is null)
            {
                valores = await _db.GlobalParameters.AsNoTracking()
                    .Where(p => InterruptoresDePagoDelAlta.Claves.Contains(p.Key))
                    .ToDictionaryAsync(p => p.Key, p => (string?)p.Value, ct);
                if (_cache is not null)
                    await _cache.SetAsync(CacheKeys.SignupPaymentSwitches, valores, CacheKeys.SignupPaymentSwitchesTtl, ct);
            }

            return InterruptoresDePagoDelAlta.Desde(valores);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "No se pudieron leer los interruptores de pago del alta: van apagados (falla cerrada).");
            return InterruptoresDePagoDelAlta.Apagados;
        }
    }
}
