using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.SignupPaymentMethods;
using MLMConquerorGlobalEdition.AdminAPI.Services;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Constants;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

/// <summary>
/// Métodos de pago del alta: encender o apagar la tarjeta y Entrax (y en qué países) sin desplegar. Viven en
/// GlobalParameters (<see cref="InterruptoresDePagoDelAlta"/>). Encender no basta: SignupAPI exige además lo
/// técnico (pasarela que cobre, credenciales de Entrax), y <see cref="Status"/> enseña qué se ofrece de verdad.
/// Guardar deja una fila de AuditTracking por cada valor que cambia y borra la caché del alta.
/// Cambiar es solo de SuperAdmin: abre o cierra una vía de cobro.
/// </summary>
[ApiController]
[Route("api/v1/admin/signup-payment-methods")]
[Authorize(Roles = AppRoles.SuperAdmin + "," + AppRoles.Admin + "," + AppRoles.BillingManager)]
public class AdminSignupPaymentMethodsController : ControllerBase
{
    public const string InvalidCountriesCode = "SIGNUP_PAYMENT_INVALID_COUNTRIES";
    public const string SignupApiUnavailable = "SIGNUP_API_UNAVAILABLE";
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(15);

    private readonly AppDbContext        _db;
    private readonly ICurrentUserService _user;
    private readonly IDateTimeProvider   _clock;
    private readonly ICacheService       _cache;
    private readonly IHttpClientFactory  _httpFactory;
    private readonly ILogger<AdminSignupPaymentMethodsController> _logger;

    public AdminSignupPaymentMethodsController(
        AppDbContext db, ICurrentUserService user, IDateTimeProvider clock, ICacheService cache,
        IHttpClientFactory httpFactory, ILogger<AdminSignupPaymentMethodsController> logger)
    {
        _db          = db;
        _user        = user;
        _clock       = clock;
        _cache       = cache;
        _httpFactory = httpFactory;
        _logger      = logger;
    }

    /// <summary>GET — los interruptores guardados (sin caché).</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var filas = await _db.GlobalParameters.AsNoTracking()
            .Where(p => InterruptoresDePagoDelAlta.Claves.Contains(p.Key))
            .ToDictionaryAsync(p => p.Key, ct);
        return Ok(ApiResponse<SignupPaymentMethodsDto>.Ok(ADto(filas)));
    }

    /// <summary>PUT — guarda los tres valores. Países: ISO2 de la tabla Countries; vacío = solo Rusia.</summary>
    [HttpPut]
    [Authorize(Roles = AppRoles.SuperAdmin)]
    public async Task<IActionResult> Update([FromBody] UpdateSignupPaymentMethodsRequest request, CancellationToken ct)
    {
        var pedidos = (request.EntraxCountries ?? [])
            .Select(c => (c ?? string.Empty).Trim().ToUpperInvariant())
            .Where(c => c.Length > 0)
            .Distinct()
            .ToList();
        var conocidos = await _db.Countries.AsNoTracking()
            .Where(c => pedidos.Contains(c.Iso2))
            .Select(c => c.Iso2.ToUpper())
            .ToListAsync(ct);
        var desconocidos = pedidos.Except(conocidos, StringComparer.OrdinalIgnoreCase).ToList();
        if (desconocidos.Count > 0)
            return BadRequest(ApiResponse<SignupPaymentMethodsDto>.Fail(InvalidCountriesCode,
                $"Unknown country codes: {string.Join(", ", desconocidos)}."));

        var nuevos = new Dictionary<string, string>
        {
            [InterruptoresDePagoDelAlta.ClaveTarjeta]      = request.CardEnabled ? "true" : "false",
            [InterruptoresDePagoDelAlta.ClaveEntrax]       = request.EntraxEnabled ? "true" : "false",
            [InterruptoresDePagoDelAlta.ClavePaisesEntrax] = InterruptoresDePagoDelAlta.TextoDePaises(pedidos)
        };

        var now   = _clock.Now;
        var filas = await _db.GlobalParameters
            .Where(p => InterruptoresDePagoDelAlta.Claves.Contains(p.Key))
            .ToDictionaryAsync(p => p.Key, ct);

        foreach (var (clave, valor) in nuevos)
        {
            if (filas.TryGetValue(clave, out var fila))
            {
                if (string.Equals(fila.Value, valor, StringComparison.Ordinal)) continue;
                var antes = fila.Value;
                fila.Value          = valor;
                fila.LastUpdateDate = now;
                fila.LastUpdateBy   = Actor;
                _db.AuditTracking.Add(Auditoria(fila, "Update", antes, now));
            }
            else
            {
                fila = new GlobalParameter
                {
                    Key = clave, Value = valor, CreatedBy = Actor, CreationDate = now,
                    Description = "Alta: metodos de pago (pantalla Metodos de pago del alta)."
                };
                _db.GlobalParameters.Add(fila);
                filas[clave] = fila;
                _db.AuditTracking.Add(Auditoria(fila, "Create", null, now));
            }

            _logger.LogWarning("Métodos de pago del alta: {Clave} = {Valor} por {Actor}.", clave, valor, Actor);
        }

        // El cambio y su historial entran juntos o no entra ninguno; después se olvida la caché del alta.
        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.SignupPaymentSwitches, ct);

        return Ok(ApiResponse<SignupPaymentMethodsDto>.Ok(ADto(filas)));
    }

    /// <summary>
    /// GET status — lo que el alta ofrece de verdad y qué falta, preguntado a SignupAPI con el Bearer del
    /// administrador (allí están la pasarela y las credenciales de Entrax).
    /// </summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var http = _httpFactory.CreateClient(SignupApiRegistration.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(http.BaseAddress!, "api/v1/signups/payment-options/status"));
        var bearer = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(bearer) && AuthenticationHeaderValue.TryParse(bearer, out var parsed))
            request.Headers.Authorization = parsed;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(StatusTimeout);
        try
        {
            using var resp = await http.SendAsync(request, timeout.Token);
            var body = await resp.Content.ReadAsStringAsync(CancellationToken.None);
            if (resp.IsSuccessStatusCode && EsObjetoJson(body))
                return new ContentResult { Content = body, ContentType = "application/json", StatusCode = 200 };
            _logger.LogWarning("Estado de pagos del alta: SignupAPI respondió {Status}.", (int)resp.StatusCode);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "Estado de pagos del alta: SignupAPI no respondió.");
        }

        return StatusCode(StatusCodes.Status502BadGateway, ApiResponse<EstadoDePagosDelAltaDto>.Fail(SignupApiUnavailable,
            "The signup service did not answer: the switches are saved, but what it offers right now is unknown."));
    }

    private static SignupPaymentMethodsDto ADto(IReadOnlyDictionary<string, GlobalParameter> filas)
    {
        var interruptores = InterruptoresDePagoDelAlta.Desde(
            filas.ToDictionary(f => f.Key, f => (string?)f.Value.Value));
        var ultima = filas.Values
            .Select(f => (Fecha: f.LastUpdateDate ?? f.CreationDate, Quien: f.LastUpdateBy ?? f.CreatedBy))
            .OrderByDescending(f => f.Fecha)
            .FirstOrDefault();
        return new()
        {
            CardEnabled     = interruptores.Tarjeta,
            EntraxEnabled   = interruptores.Entrax,
            EntraxCountries = interruptores.PaisesEntrax,
            LastUpdateDate  = filas.Count > 0 ? ultima.Fecha : null,
            LastUpdateBy    = filas.Count > 0 ? ultima.Quien : null
        };
    }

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
        // Mismo criterio que el resto de AuditTracking: el id del usuario, que no cambia aunque cambie el correo.
        ChangedBy  = string.IsNullOrWhiteSpace(_user.UserId) ? Actor : _user.UserId,
        ChangedAt  = now
    };

    private static bool EsObjetoJson(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
