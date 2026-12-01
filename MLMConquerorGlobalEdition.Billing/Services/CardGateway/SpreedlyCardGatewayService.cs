using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MLMConquerorGlobalEdition.Domain.Entities.Billing;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.Billing.Services.CardGateway;

/// <summary>
/// Universal Spreedly proxy that handles ALL CardProcessor values.
///
/// Per BILLING-RULES §3:
///   - Every member's card is vaulted ONCE at Spreedly as a payment_method_token.
///   - At charge time, the routing engine selects the downstream gateway and passes its
///     Spreedly gateway token here. We call Spreedly with both tokens; Spreedly proxies
///     the charge to the downstream processor.
///   - We do NOT use Spreedly's own routing/adaptive-acceptance features.
///   - The seven per-processor stub classes are replaced by this single proxy.
///
/// Configuration in ApiCredential: el mapeo de columnas vive en un solo sitio,
/// <see cref="CredencialesSpreedly"/> (Domain), y se lee de ahi:
///   - Fila "Spreedly": Environment key, Access secret y SCA provider key (3DS Global).
///   - Una fila por CardProcessor (e.g. "NmiSpreedly", "CheckoutEUR", …): el gateway token que
///     Spreedly asigna al dar de alta ese procesador. Se cargan desde Billing -> Credentials.
///
/// Real HTTP wiring to Spreedly's purchase endpoint is a functional STUB until credentials
/// land. The stub logs the full intended request shape for debuggability.
///
/// Decisión de Nick (30-nov-2026): por defecto el gateway lo elige Spreedly con sus Workflows (GlobalParameters
/// Billing.CardRouting = Spreedly). El router manda entonces <see cref="CardProcessor.SpreedlyWorkflow"/>: la
/// compra va al endpoint de workflows SIN gateway token, con el workflow key de la fila Spreedly
/// (<see cref="CredencialesSpreedly.WorkflowKeyCifrada"/>) o, si no hay, el Default Workflow del entorno. Lo
/// anterior ("We do NOT use Spreedly's own routing") sigue valiendo solo con el modo "Rules".
///
/// Ambiente: las filas de ApiCredential se buscan por (ServiceKey, Environment) con el ambiente de
/// <see cref="OpcionesSpreedly"/> (Billing:Spreedly:Environment). Sin ambiente válido no se cobra.
/// </summary>
public class SpreedlyCardGatewayService : ICardGatewayService
{
    // ICardGatewayService.Processor is returned by the resolver; this service
    // is used for ALL processors, so the DI resolver bypasses this property.
    // We expose a sentinel value; callers should use ICardGatewayResolver.Resolve.
    public CardProcessor Processor => CardProcessor.NmiSpreedly; // nominal; resolver ignores it

    private const string SpreedlyServiceKey = CredencialesSpreedly.ServiceKey;

    private readonly AppDbContext _db;
    private readonly ILogger<SpreedlyCardGatewayService> _logger;
    private readonly OpcionesSpreedly _opciones;

    public SpreedlyCardGatewayService(
        AppDbContext db,
        ILogger<SpreedlyCardGatewayService> logger,
        IOptions<OpcionesSpreedly> opciones)
    {
        _db       = db;
        _logger   = logger;
        _opciones = opciones.Value;
    }

    /// <summary>Fallo común cuando Billing:Spreedly:Environment falta o no es Sandbox/Production.</summary>
    private Result<T> SinAmbiente<T>() => Result<T>.Failure(
        "SPREEDLY_ENVIRONMENT_NOT_CONFIGURED",
        $"Billing:Spreedly:Environment is '{_opciones.Environment ?? "(empty)"}'. Set it to Sandbox or Production " +
        "(environment variable Billing__Spreedly__Environment) so the right ApiCredential row is used.");

    /// <summary>La fila de ApiCredential de <paramref name="serviceKey"/> en el ambiente configurado.</summary>
    private Task<ApiCredential?> FilaAsync(string serviceKey, CancellationToken ct)
    {
        var ambiente = _opciones.Environment;
        return _db.ApiCredentials
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ServiceKey == serviceKey && c.Environment == ambiente && !c.IsDeleted, ct);
    }

    public async Task<Result<GatewayChargeResult>> ChargeAsync(
        GatewayChargeRequest req,
        CancellationToken ct = default)
        => await ChargeWithProcessorAsync(req, req.DownstreamProcessor, ct);

    /// <summary>
    /// Core charge path. Accepts an explicit <paramref name="processor"/> so the resolver can
    /// call this for any CardProcessor value without needing per-processor subclasses.
    /// </summary>
    public async Task<Result<GatewayChargeResult>> ChargeWithProcessorAsync(
        GatewayChargeRequest req,
        CardProcessor processor,
        CancellationToken ct = default)
    {
        // 1. Validate member's Spreedly payment_method_token
        if (string.IsNullOrWhiteSpace(req.SpreedlyPaymentMethodToken))
        {
            _logger.LogWarning(
                "[Spreedly] Member {MemberId}: SpreedlyPaymentMethodToken is missing. Cannot charge.",
                req.MemberId);
            return Result<GatewayChargeResult>.Failure(
                "SPREEDLY_MEMBER_TOKEN_MISSING",
                $"Member {req.MemberId} has no Spreedly payment_method_token. Vault the card through Spreedly before charging.");
        }

        // 2. Resolve the Spreedly environment credential (en el ambiente configurado)
        if (!_opciones.Configurado)
            return SinAmbiente<GatewayChargeResult>();

        var spreedlyCred = await FilaAsync(SpreedlyServiceKey, ct);

        if (spreedlyCred is null || !spreedlyCred.IsActive)
            return Result<GatewayChargeResult>.Failure(
                "SPREEDLY_CREDENTIAL_MISSING",
                $"ApiCredential 'Spreedly' ({_opciones.Environment}) is missing or inactive. Configure it via the admin Credentials page.");

        if (string.IsNullOrWhiteSpace(CredencialesSpreedly.EnvironmentKeyCifrada(spreedlyCred)))
            return Result<GatewayChargeResult>.Failure(
                "SPREEDLY_CREDENTIAL_INCOMPLETE",
                $"ApiCredential 'Spreedly' has no {CredencialesSpreedly.RotuloEnvironmentKey} ({CredencialesSpreedly.ColumnaEnvironmentKey}).");

        // 3. Spreedly decide el gateway: sin gateway token de procesador.
        if (processor == CardProcessor.SpreedlyWorkflow)
            return SimularCompraPorWorkflow(req, spreedlyCred);

        // 3. Resolve downstream-gateway-token for the chosen processor (modo "Rules")
        var processorKey = processor.ToString(); // e.g. "NmiSpreedly", "CheckoutEUR"
        var processorCred = await FilaAsync(processorKey, ct);

        if (processorCred is null)
            return Result<GatewayChargeResult>.Failure(
                "SPREEDLY_DOWNSTREAM_TOKEN_MISSING",
                $"ApiCredential '{processorKey}' not found. " +
                $"Provision the processor in Spreedly and store the resulting gateway token via the admin Credentials page.");

        var gatewayTokenCifrado = CredencialesSpreedly.GatewayTokenCifrado(processorCred);
        if (string.IsNullOrWhiteSpace(gatewayTokenCifrado))
            return Result<GatewayChargeResult>.Failure(
                "SPREEDLY_DOWNSTREAM_TOKEN_NOT_SET",
                $"ApiCredential '{processorKey}'.SpreedlyGatewayTokenEncrypted is not set. " +
                $"After provisioning the gateway in Spreedly, copy the gateway_token into the admin Credentials page.");

        // 4. Log intended request shape (useful before real HTTP wiring lands)
        _logger.LogInformation(
            "[Spreedly][STUB] Charge request — " +
            "Processor: {Processor}, MemberId: {MemberId}, Amount: {Amount} {Currency}, " +
            "PaymentMethodToken: {PmToken}, DownstreamGatewayToken: {GwToken} (masked), " +
            "IsRecurring: {IsRecurring}, NetworkTransactionId: {NtxId}.",
            processor,
            req.MemberId,
            req.Amount,
            req.Currency,
            req.SpreedlyPaymentMethodToken,
            gatewayTokenCifrado[..Math.Min(8, gatewayTokenCifrado.Length)] + "…",
            req.IsRecurring,
            req.NetworkTransactionId ?? "(none)");

        // 5. Stub response — replace with real Spreedly HTTP call when credentials are wired
        //    Spreedly endpoint: POST https://core.spreedly.com/v1/gateways/{gateway_token}/purchase.json
        //    Body: { "transaction": { "payment_method_token": "...", "amount": ..., "currency_code": "...",
        //                             "retain_on_success": true } }
        //    Recurring billing: include "stored_credential" { "initiator": "merchant", "reason": "recurring",
        //                                                       "initial_transaction_id": "<networkTxId>" }
        var simulatedTxId = $"simulated-spreedly-txn-{Guid.NewGuid():N}";

        _logger.LogInformation(
            "[Spreedly][STUB] Simulated success — TxId: {TxId}, Processor: {Processor}.",
            simulatedTxId, processor);

        return Result<GatewayChargeResult>.Success(new GatewayChargeResult
        {
            GatewayTransactionId = simulatedTxId,
            Status               = "simulated_success",
            RawResponse          = $"{{\"stub\":true,\"processor\":\"{processor}\",\"transaction_token\":\"{simulatedTxId}\"}}"
        });
    }

    /// <summary>
    /// STUB de la compra con Workflows de Spreedly (Composer purchase). No hay llamada HTTP todavía: deja en el log
    /// lo que se mandaría. Endpoint: POST https://core.spreedly.com/v1/transactions/purchase.json con
    /// { "transaction": { "workflow_key": "(key o null)", "payment_method_token": "...", "amount": ...,
    /// "currency_code": "USD", "retain_on_success": true } }. Con workflow_key null Spreedly usa el Default Workflow
    /// del entorno. Ver https://developer.spreedly.com/reference/composerpurchase.
    /// </summary>
    private Result<GatewayChargeResult> SimularCompraPorWorkflow(GatewayChargeRequest req, ApiCredential spreedlyCred)
    {
        // El workflow key va cifrado y aquí no hace falta descifrarlo: el stub solo dice si hay uno.
        var conWorkflowKey = !string.IsNullOrWhiteSpace(CredencialesSpreedly.WorkflowKeyCifrada(spreedlyCred));
        var workflow       = conWorkflowKey ? "configured" : "default";

        _logger.LogInformation(
            "[Spreedly][STUB] Charge request via Spreedly Workflows (Spreedly routes) — " +
            "Endpoint: POST /v1/transactions/purchase.json (no gateway token), Workflow: {Workflow}, " +
            "Environment: {Environment}, MemberId: {MemberId}, Amount: {Amount} {Currency}, " +
            "PaymentMethodToken: {PmToken}, IsRecurring: {IsRecurring}, NetworkTransactionId: {NtxId}.",
            conWorkflowKey ? "workflow key of the Spreedly row" : "Default Workflow of the environment",
            _opciones.Environment,
            req.MemberId,
            req.Amount,
            req.Currency,
            req.SpreedlyPaymentMethodToken,
            req.IsRecurring,
            req.NetworkTransactionId ?? "(none)");

        var simulatedTxId = $"simulated-spreedly-txn-{Guid.NewGuid():N}";

        _logger.LogInformation(
            "[Spreedly][STUB] Simulated success — TxId: {TxId}, Processor: {Processor}.",
            simulatedTxId, CardProcessor.SpreedlyWorkflow);

        return Result<GatewayChargeResult>.Success(new GatewayChargeResult
        {
            GatewayTransactionId = simulatedTxId,
            Status               = "simulated_success",
            RawResponse          = $"{{\"stub\":true,\"processor\":\"{CardProcessor.SpreedlyWorkflow}\",\"workflow\":\"{workflow}\",\"transaction_token\":\"{simulatedTxId}\"}}"
        });
    }

    public async Task<Result<bool>> RefundAsync(
        string gatewayTransactionId,
        decimal amount,
        CancellationToken ct = default)
        => await RefundWithProcessorAsync(gatewayTransactionId, amount, CardProcessor.NmiSpreedly, ct);

    public async Task<Result<bool>> RefundWithProcessorAsync(
        string gatewayTransactionId,
        decimal amount,
        CardProcessor processor,
        CancellationToken ct = default)
    {
        // 1. Resolve Spreedly credential (en el ambiente configurado)
        if (!_opciones.Configurado)
            return SinAmbiente<bool>();

        var spreedlyCred = await FilaAsync(SpreedlyServiceKey, ct);

        if (spreedlyCred is null || !spreedlyCred.IsActive || string.IsNullOrWhiteSpace(CredencialesSpreedly.EnvironmentKeyCifrada(spreedlyCred)))
            return Result<bool>.Failure(
                "SPREEDLY_CREDENTIAL_MISSING",
                "ApiCredential 'Spreedly' is missing, inactive, or has no ApiKeyEncrypted.");

        // 2. Resolve downstream token. La devolución de un cobro por Workflow va contra la transacción y no lleva
        //    gateway token de procesador.
        var processorKey  = processor.ToString();
        var processorCred = processor == CardProcessor.SpreedlyWorkflow ? null : await FilaAsync(processorKey, ct);

        if (processor != CardProcessor.SpreedlyWorkflow
            && (processorCred is null || string.IsNullOrWhiteSpace(CredencialesSpreedly.GatewayTokenCifrado(processorCred))))
            return Result<bool>.Failure(
                "SPREEDLY_DOWNSTREAM_TOKEN_NOT_SET",
                $"ApiCredential '{processorKey}'.SpreedlyGatewayTokenEncrypted is not set.");

        _logger.LogInformation(
            "[Spreedly][STUB] Refund — GatewayTxId: {TxId}, Amount: {Amount}, Processor: {Processor}.",
            gatewayTransactionId, amount, processor);

        // Spreedly endpoint: POST https://core.spreedly.com/v1/transactions/{transaction_token}/credit.json
        return Result<bool>.Success(true);
    }
}
