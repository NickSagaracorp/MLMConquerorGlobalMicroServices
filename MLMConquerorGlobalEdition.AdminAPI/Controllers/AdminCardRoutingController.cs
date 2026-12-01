using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.CardRouting;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Constants;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

/// <summary>
/// Quién rutea los cobros con tarjeta (<see cref="RuteoDeTarjeta"/>, GlobalParameters Billing.CardRouting):
/// Spreedly con sus Workflows (por defecto, decisión de Nick del 30-nov-2026) o el motor de reglas propio de
/// Billing. Lo cambia la pantalla Billing → Gateways, sin desplegar. Guardar deja una fila de AuditTracking si el
/// valor cambia y borra la caché que leen Billing y el router de AdminAPI. Cambiar es solo de SuperAdmin: decide
/// por dónde sale el dinero de cada cobro con tarjeta.
/// </summary>
[ApiController]
[Route("api/v1/admin/billing/card-routing")]
[Authorize(Roles = AppRoles.SuperAdmin + "," + AppRoles.Admin + "," + AppRoles.BillingManager)]
public class AdminCardRoutingController : ControllerBase
{
    public const string InvalidModeCode = "CARD_ROUTING_INVALID_MODE";

    private readonly AppDbContext        _db;
    private readonly ICurrentUserService _user;
    private readonly IDateTimeProvider   _clock;
    private readonly ICacheService       _cache;
    private readonly ILogger<AdminCardRoutingController> _logger;

    public AdminCardRoutingController(
        AppDbContext db, ICurrentUserService user, IDateTimeProvider clock, ICacheService cache,
        ILogger<AdminCardRoutingController> logger)
    {
        _db     = db;
        _user   = user;
        _clock  = clock;
        _cache  = cache;
        _logger = logger;
    }

    /// <summary>GET — el modo guardado (sin caché). Sin fila o ilegible: Spreedly.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var fila = await _db.GlobalParameters.AsNoTracking().FirstOrDefaultAsync(p => p.Key == RuteoDeTarjeta.Clave, ct);
        return Ok(ApiResponse<CardRoutingDto>.Ok(ADto(fila)));
    }

    /// <summary>PUT — guarda "Spreedly" o "Rules".</summary>
    [HttpPut]
    [Authorize(Roles = AppRoles.SuperAdmin)]
    public async Task<IActionResult> Update([FromBody] UpdateCardRoutingRequest request, CancellationToken ct)
    {
        if (!RuteoDeTarjeta.TryParse(request?.Mode, out var modo))
            return BadRequest(ApiResponse<CardRoutingDto>.Fail(InvalidModeCode,
                $"Mode must be '{RuteoDeTarjeta.ValorSpreedly}' or '{RuteoDeTarjeta.ValorRules}'."));

        var valor = RuteoDeTarjeta.Texto(modo);
        var now   = _clock.Now;
        var fila  = await _db.GlobalParameters.FirstOrDefaultAsync(p => p.Key == RuteoDeTarjeta.Clave, ct);

        if (fila is null)
        {
            fila = new GlobalParameter
            {
                Key = RuteoDeTarjeta.Clave, Value = valor, CreatedBy = Actor, CreationDate = now,
                Description = "Billing: quien rutea los cobros con tarjeta (Spreedly o Rules). Pantalla Billing -> Gateways."
            };
            _db.GlobalParameters.Add(fila);
            _db.AuditTracking.Add(Auditoria(fila, "Create", null, now));
        }
        else if (!string.Equals(fila.Value, valor, StringComparison.Ordinal))
        {
            var antes = fila.Value;
            fila.Value          = valor;
            fila.LastUpdateDate = now;
            fila.LastUpdateBy   = Actor;
            _db.AuditTracking.Add(Auditoria(fila, "Update", antes, now));
        }
        else
        {
            return Ok(ApiResponse<CardRoutingDto>.Ok(ADto(fila)));
        }

        _logger.LogWarning("Ruteo de tarjetas: {Clave} = {Valor} por {Actor}.", RuteoDeTarjeta.Clave, valor, Actor);

        // El cambio y su historial entran juntos; después se olvida la caché que leen los routers.
        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.BillingCardRouting, ct);

        return Ok(ApiResponse<CardRoutingDto>.Ok(ADto(fila)));
    }

    private static CardRoutingDto ADto(GlobalParameter? fila) => new()
    {
        Mode           = RuteoDeTarjeta.Texto(RuteoDeTarjeta.Desde(fila?.Value)),
        LastUpdateDate = fila is null ? null : fila.LastUpdateDate ?? fila.CreationDate,
        LastUpdateBy   = fila is null ? null : fila.LastUpdateBy ?? fila.CreatedBy
    };

    private string Actor
    {
        get
        {
            var who = !string.IsNullOrWhiteSpace(_user.Email) ? _user.Email : _user.UserId;
            return who.Length <= 100 ? who : who[..100];
        }
    }

    private GeneralAuditTracking Auditoria(GlobalParameter fila, string accion, string? antes, DateTime now) => new()
    {
        EntityName = nameof(GlobalParameter),
        EntityId   = fila.Id > 0 ? fila.Id.ToString() : fila.Key,   // la fila nueva aun no tiene Id
        Action     = accion,
        OldValues  = antes is null ? null : JsonSerializer.Serialize(new { fila.Key, Value = antes }),
        NewValues  = JsonSerializer.Serialize(new { fila.Key, fila.Value }),
        ChangedBy  = string.IsNullOrWhiteSpace(_user.UserId) ? Actor : _user.UserId,
        ChangedAt  = now
    };
}
