using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Services.Crypto;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Constants;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.CompleteSignup;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.ConfirmCryptoPayment;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SelectProducts;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupAmbassador;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupMember;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetMembershipLevels;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetProducts;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.ValidateReplicateSite;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.ValidateSponsor;
using MLMConquerorGlobalEdition.SignupAPI.Features.Countries;
using MLMConquerorGlobalEdition.SignupAPI.Features.Tokens.ValidateToken;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Services.Entrax;

namespace MLMConquerorGlobalEdition.SignupAPI.Controllers;

/// <summary>
/// El alta. Cerrado por defecto: cada acción que tiene que ser anónima —los pasos del alta, que
/// ocurren antes de que exista la cuenta, y sus consultas de apoyo— lo declara con
/// [AllowAnonymous]. Una acción nueva sin atributo exige sesión.
/// </summary>
[ApiController]
[Route("api/v1/signups")]
[Authorize]
public class SignupsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IFraudFingerprintService _fraud;

    public SignupsController(IMediator mediator, IFraudFingerprintService fraud)
    {
        _mediator = mediator;
        _fraud    = fraud;
    }

    [HttpPost("ambassador")]
    [AllowAnonymous]
    public async Task<IActionResult> SignupAmbassador(
        [FromBody] AmbassadorSignupRequest request, CancellationToken ct)
    {
        var fp = await _fraud.RecordAsync(
            request.VisitorId, SignupRiskFlow.AmbassadorSignup,
            request.SponsorReplicateSite, ResolveClientIp(), Request.Headers.UserAgent.ToString(),
            null, null, ct);

        if (fp.IsFlagged)
            return BadRequest(ApiResponse<SignupResponse>.Fail(
                "SIGNUP_BLOCKED", "We can't process this signup right now. Please contact support."));

        var result = await _mediator.Send(new SignupAmbassadorCommand(request), ct);
        if (!result.IsSuccess)
            return SignupFailure(result);
        return Ok(ApiResponse<SignupResponse>.Ok(result.Value!));
    }

    [HttpPost("member")]
    [AllowAnonymous]
    public async Task<IActionResult> SignupMember(
        [FromBody] MemberSignupRequest request, CancellationToken ct)
    {
        var fp = await _fraud.RecordAsync(
            request.VisitorId, SignupRiskFlow.MemberSignup,
            request.SponsorReplicateSite, ResolveClientIp(), Request.Headers.UserAgent.ToString(),
            null, null, ct);

        if (fp.IsFlagged)
            return BadRequest(ApiResponse<SignupResponse>.Fail(
                "SIGNUP_BLOCKED", "We can't process this signup right now. Please contact support."));

        var result = await _mediator.Send(new SignupMemberCommand(request), ct);
        if (!result.IsSuccess)
            return SignupFailure(result);
        return Ok(ApiResponse<SignupResponse>.Ok(result.Value!));
    }

    /// <summary>
    /// Respuesta de un alta fallida. Candado del patrocinador ocupado, 409 (reintentar);
    /// patrocinador sin Node, 503 (el alta no se pudo completar); el resto, 400 como siempre.
    /// </summary>
    private IActionResult SignupFailure(Result<SignupResponse> result)
    {
        var body = ApiResponse<SignupResponse>.Fail(result.ErrorCode!, result.Error!);
        return result.ErrorCode switch
        {
            SignupGenealogyErrors.SponsorBusy     => Conflict(body),
            SignupGenealogyErrors.EmailBusy       => Conflict(body),
            SignupGenealogyErrors.SponsorNotReady => StatusCode(StatusCodes.Status503ServiceUnavailable, body),
            // Alta sin patrocinador y sin miembro corporativo activo: configuración, no un error del aspirante.
            SignupSponsor.CorporateSponsorNotConfiguredCode => StatusCode(StatusCodes.Status503ServiceUnavailable, body),
            _                                     => BadRequest(body)
        };
    }

    /// <summary>
    /// IP publica del cliente. Detras del balanceador la resuelve UseForwardedHeaders (ProxyHosting),
    /// que solo acepta el salto del balanceador. Antes se tomaba la PRIMERA entrada de X-Forwarded-For,
    /// que es la que escribe el propio cliente: cualquiera podia inventarse la IP y saltarse el
    /// control de altas duplicadas por IP.
    /// </summary>
    private string? ResolveClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();


    [HttpPost("{signupId}/select-products")]
    [AllowAnonymous]
    public async Task<IActionResult> SelectProducts(
        string signupId, [FromBody] SelectProductsRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new SelectProductsCommand(signupId, request), ct);
        if (!result.IsSuccess)
        {
            var body = ApiResponse<bool>.Fail(result.ErrorCode!, result.Error!);
            return result.ErrorCode == SignupOrderClaim.SignupAlreadySettledCode ? Conflict(body) : BadRequest(body);
        }
        return Ok(ApiResponse<bool>.Ok(true, "Products selected successfully."));
    }


    [HttpPost("{signupId}/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> CompleteSignup(
        string signupId, [FromBody] CompleteSignupRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new CompleteSignupCommand(signupId, request), ct);
        if (!result.IsSuccess)
        {
            // Candado del token ocupado u otro QR en creación: no se hizo nada y se puede repetir.
            // Alta ya activada por otro pago (Entrax tardío, cripto): 409, esta llamada no activó nada.
            // Entrax sin QR usable: 502, el aspirante reintenta o elige otro método.
            // Tarjeta apagada (Signup:CardEnabled), código de descuento (no hay sistema de códigos) o método no
            // admitido: 400 definitivo, el pedido sigue en Pending para otro método.
            var body = ApiResponse<SignupResponse>.Fail(result.ErrorCode!, result.Error!);
            return result.ErrorCode switch
            {
                CompleteSignupHandler.CardPaymentsDisabledCode
                    or CompleteSignupHandler.DiscountCodesDisabledCode
                    or CompleteSignupHandler.PaymentMethodNotSupportedCode => BadRequest(body),
                CompleteSignupHandler.TokenBusyCode or EntraxSignupErrors.InProgress
                    or EntraxSignupErrors.QrAlreadyActive or EntraxSignupErrors.PaymentConfirming
                    or CompleteSignupHandler.SignupAlreadySettledCode => Conflict(body),
                EntraxSignupErrors.Unavailable => StatusCode(StatusCodes.Status502BadGateway, body),
                // Tarjeta encendida sin pasarela que cobre: 503, no se hizo nada; rechazada por la pasarela: 402.
                SignupCardPayments.GatewayNotChargingCode => StatusCode(StatusCodes.Status503ServiceUnavailable, body),
                SignupCardPayments.CardDeclinedCode => StatusCode(StatusCodes.Status402PaymentRequired, body),
                _ => BadRequest(body)
            };
        }
        return Ok(ApiResponse<SignupResponse>.Ok(result.Value!));
    }


    /// <summary>
    /// POST /api/v1/signups/{signupId}/confirm-crypto-payment — confirma a mano que el cobro en
    /// cripto de un alta entró: activa miembro y suscripción y dispara comisiones y deltas.
    ///
    /// LA COMPROBACIÓN DE ROL ESTÁ AQUÍ, EN EL SERVIDOR, y no solo en el botón de AdminWeb ni
    /// solo en AdminAPI. AdminAPI reenvía a este endpoint el Bearer del administrador que pulsó,
    /// así que quien intente llamar a cualquiera de los dos directamente con un token de un rol
    /// que no está en la lista se lleva un 403 igual. Los dos servicios validan contra el mismo
    /// emisor, la misma audiencia y la misma clave pública, de modo que el JWT que emite AdminAPI
    /// vale aquí sin ningún puente de confianza inventado.
    /// </summary>
    [HttpPost("{signupId}/confirm-crypto-payment")]
    [Authorize(Roles = AppRoles.CryptoPaymentApprovers)]
    public async Task<IActionResult> ConfirmCryptoPayment(
        string signupId, [FromBody] ConfirmCryptoPaymentRequest request, CancellationToken ct)
    {
        // Quién aprueba sale de los claims, nunca del cuerpo: si el llamante pudiera elegir a
        // nombre de quién queda el rastro, el rastro no auditaría nada.
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue("sub")
                  ?? string.Empty;
        var email  = User.FindFirstValue(ClaimTypes.Email)
                  ?? User.FindFirstValue("email")
                  ?? string.Empty;

        var result = await _mediator.Send(
            new ConfirmCryptoPaymentCommand(signupId, request, userId, email), ct);

        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                "CRYPTO_PAYMENT_NOT_FOUND" => NotFound(
                    ApiResponse<ConfirmCryptoPaymentResponse>.Fail(result.ErrorCode!, result.Error!)),
                "CRYPTO_PAYMENT_ALREADY_CONFIRMED" or ConfirmCryptoPaymentHandler.CancelledCode => Conflict(
                    ApiResponse<ConfirmCryptoPaymentResponse>.Fail(result.ErrorCode!, result.Error!)),
                _ => BadRequest(
                    ApiResponse<ConfirmCryptoPaymentResponse>.Fail(result.ErrorCode!, result.Error!))
            };
        }

        return Ok(ApiResponse<ConfirmCryptoPaymentResponse>.Ok(
            result.Value!, "Crypto payment confirmed. Membership activated."));
    }


    [HttpPost("validate-replicate-site")]
    [AllowAnonymous]
    public async Task<IActionResult> ValidateReplicateSite(
        [FromBody] ValidateReplicateSiteRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ValidateReplicateSiteQuery(request.Slug), ct);
        if (!result.IsSuccess)
            return Conflict(ApiResponse<bool>.Fail(result.ErrorCode!, result.Error!));
        return Ok(ApiResponse<bool>.Ok(true, "Slug is available."));
    }

    [HttpPost("validate-sponsor")]
    [AllowAnonymous]
    public async Task<IActionResult> ValidateSponsor(
        [FromBody] ValidateSponsorRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ValidateSponsorQuery(request.SponsorMemberId), ct);
        if (!result.IsSuccess)
            return NotFound(ApiResponse<SponsorInfoResponse>.Fail(result.ErrorCode!, result.Error!));
        return Ok(ApiResponse<SponsorInfoResponse>.Ok(result.Value!));
    }

    /// <summary>
    /// Real-time token validation for the join page.
    /// Always returns 200 with a structured ValidateTokenResponse to prevent enumeration attacks.
    /// </summary>
    [HttpPost("validate-token")]
    [AllowAnonymous]
    public async Task<IActionResult> ValidateToken(
        [FromBody] ValidateTokenRequest request, CancellationToken ct)
    {
        // Telemetry — token validation is informational. Awaited (not fire-and-forget) because
        // both this call and the mediator handler share the request-scoped AppDbContext, and
        // running them concurrently triggers EF Core's ConcurrencyDetector. The recording is
        // a single INSERT plus a COUNT, so the latency cost is negligible.
        await _fraud.RecordAsync(
            request.VisitorId, SignupRiskFlow.TokenValidation,
            request.SponsorReplicateSite, ResolveClientIp(), Request.Headers.UserAgent.ToString(),
            null, null, ct);

        var result = await _mediator.Send(new ValidateTokenQuery(request), ct);

        // The handler is designed to ALWAYS return Result.Success with a structured payload.
        // If a pipeline behavior (e.g. ErrorHandlingBehavior) converts an unhandled exception
        // into Result.Failure, surface a generic invalid response to the client — never leak
        // the internal error.
        if (!result.IsSuccess || result.Value is null)
        {
            return Ok(ApiResponse<ValidateTokenResponse>.Ok(new ValidateTokenResponse
            {
                Valid   = false,
                Message = "This token is not valid for this signup."
            }));
        }

        return Ok(ApiResponse<ValidateTokenResponse>.Ok(result.Value));
    }

    [HttpGet("membership-levels")]
    [AllowAnonymous]
    public async Task<IActionResult> GetMembershipLevels(CancellationToken ct)
    {
        var result = await _mediator.Send(new GetMembershipLevelsQuery(), ct);
        return Ok(ApiResponse<IEnumerable<MembershipLevelDto>>.Ok(result.Value!));
    }

    [HttpGet("products")]
    [AllowAnonymous]
    public async Task<IActionResult> GetProducts(
        [FromQuery] string? countryIso2 = null,
        [FromQuery] string? lang = null,
        CancellationToken ct = default)
    {
        // lang: el idioma de la pagina del alta; la descripcion de cada producto sale en ese idioma si esta traducida.
        var result = await _mediator.Send(new GetProductsQuery(countryIso2, lang), ct);
        if (!result.IsSuccess)
            return StatusCode(500, ApiResponse<IEnumerable<ProductDto>>.Fail(result.ErrorCode!, result.Error!));
        return Ok(ApiResponse<IEnumerable<ProductDto>>.Ok(result.Value!));
    }

    [HttpGet("countries")]
    [AllowAnonymous]
    public async Task<IActionResult> GetCountries(CancellationToken ct)
    {
        var result = await _mediator.Send(new GetCountriesQuery(), ct);
        return Ok(ApiResponse<List<CountryLookupDto>>.Ok(result.Value!));
    }

    /// <summary>
    /// GET api/v1/signups/crypto-deposit-addresses — monedas con dirección de depósito configurada en
    /// Admin → Global Parameters. Anónimo: lo pide el alta antes de que exista la cuenta, y una
    /// dirección de depósito no es un secreto (se le enseña a cualquiera que vaya a pagar).
    ///
    /// Al ser anónimo se cachea 60 s para que no sea una consulta a la base gratis por petición. Un
    /// cambio de dirección en el admin tarda como mucho eso en verse aquí; CompleteSignup no usa
    /// esta caché, valida contra la lectura fresca.
    /// </summary>
    [HttpGet("crypto-deposit-addresses")]
    [AllowAnonymous]
    public async Task<IActionResult> GetCryptoDepositAddresses(
        [FromServices] ICryptoDepositAddressReader reader, [FromServices] IMemoryCache cache, CancellationToken ct)
    {
        var addresses = await cache.GetOrCreateAsync(CryptoDepositAddressesCacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CryptoDepositAddressesTtl;
            return reader.GetConfiguredAsync(ct);
        }) ?? [];
        return Ok(ApiResponse<IReadOnlyList<CryptoDepositAddressDto>>.Ok(addresses));
    }

    public const string CryptoDepositAddressesCacheKey = "signups:crypto-deposit-addresses";
    public static readonly TimeSpan CryptoDepositAddressesTtl = TimeSpan.FromSeconds(60);
}
