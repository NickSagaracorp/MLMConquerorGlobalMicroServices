using FluentAssertions;
using Moq;
using MLMConquerorGlobalEdition.Billing.Services.CardGateway;
using MLMConquerorGlobalEdition.Billing.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Billing;
using MLMConquerorGlobalEdition.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MLMConquerorGlobalEdition.Billing.Tests.Services;

/// <summary>
/// Unit tests for SpreedlyCardGatewayService — the universal Spreedly proxy.
///
/// Per BILLING-RULES §3:
///  - Requires the member's SpreedlyPaymentMethodToken (from MemberCreditCard).
///  - Requires the "Spreedly" ApiCredential (API auth key).
///  - Requires the per-processor ApiCredential.SpreedlyGatewayTokenEncrypted.
///  - On success: returns a simulated transaction ID starting with "simulated-spreedly-txn-".
/// </summary>
public class SpreedlyCardGatewayServiceTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private static ILogger<SpreedlyCardGatewayService> Logger()
        => new Mock<ILogger<SpreedlyCardGatewayService>>().Object;

    /// <summary>El ambiente de las filas que se siembran abajo (Production) salvo que la prueba pida otro.</summary>
    private static IOptions<OpcionesSpreedly> Opciones(string? ambiente = "Production")
        => Options.Create(new OpcionesSpreedly { Environment = ambiente });

    private static GatewayChargeRequest MakeRequest(string? spreedlyToken = "spm_test_token_123") => new()
    {
        MemberId                  = "member-1",
        Amount                    = 99m,
        Currency                  = "USD",
        Description               = "Test recurring charge",
        TokenizedCardRef          = "tok_abc",
        NetworkTransactionId      = "ntxn_abc",
        IsRecurring               = true,
        SpreedlyPaymentMethodToken = spreedlyToken,
        DownstreamProcessor       = CardProcessor.NmiSpreedly
    };

    private static async Task SeedSpreedlyCredentialAsync(
        Repository.Context.AppDbContext db,
        bool active = true,
        string? apiKey = "ENC:test-spreedly-env-key",
        string environment = "Production",
        string? workflowKey = null)
    {
        var cred = new ApiCredential
        {
            ServiceKey   = "Spreedly",
            IsActive     = active,
            Environment  = environment,
            BaseUrl      = "https://core.spreedly.com",
            CreationDate = DateTime.UtcNow,
            CreatedBy    = "test",
            LastUpdateDate = DateTime.UtcNow
        };
        if (apiKey is not null)
            cred.ApiKeyEncrypted = apiKey;
        if (workflowKey is not null)
            cred.MerchantIdEncrypted = workflowKey;   // CredencialesSpreedly.WorkflowKeyCifrada
        db.ApiCredentials.Add(cred);
        await db.SaveChangesAsync();
    }

    private static async Task SeedProcessorCredentialAsync(
        Repository.Context.AppDbContext db,
        CardProcessor processor = CardProcessor.NmiSpreedly,
        string? gatewayToken = "ENC:spreedly-gw-token-nmi",
        string environment = "Production")
    {
        var cred = new ApiCredential
        {
            ServiceKey   = processor.ToString(),
            IsActive     = true,
            Environment  = environment,
            CreationDate = DateTime.UtcNow,
            CreatedBy    = "test",
            LastUpdateDate = DateTime.UtcNow
        };
        if (gatewayToken is not null)
            cred.SpreedlyGatewayTokenEncrypted = gatewayToken;
        db.ApiCredentials.Add(cred);
        await db.SaveChangesAsync();
    }

    // ── Missing SpreedlyPaymentMethodToken → failure ──────────────────────

    [Fact]
    public async Task ChargeAsync_WhenSpreedlyTokenMissing_ReturnsMemberTokenMissingFailure()
    {
        using var db  = TestDbContextFactory.Create();
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var req = MakeRequest(spreedlyToken: null);
        var result = await svc.ChargeWithProcessorAsync(req, CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_MEMBER_TOKEN_MISSING");
    }

    [Fact]
    public async Task ChargeAsync_WhenSpreedlyTokenEmpty_ReturnsMemberTokenMissingFailure()
    {
        using var db  = TestDbContextFactory.Create();
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var req = MakeRequest(spreedlyToken: string.Empty);
        var result = await svc.ChargeWithProcessorAsync(req, CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_MEMBER_TOKEN_MISSING");
    }

    // ── Missing Spreedly master credential → failure ──────────────────────

    [Fact]
    public async Task ChargeAsync_WhenSpreedlyCredentialMissing_ReturnsCredentialMissingFailure()
    {
        using var db  = TestDbContextFactory.Create();
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());
        // No credentials seeded at all
        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING");
    }

    [Fact]
    public async Task ChargeAsync_WhenSpreedlyCredentialInactive_ReturnsCredentialMissingFailure()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, active: false);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING");
    }

    [Fact]
    public async Task ChargeAsync_WhenSpreedlyApiKeyNotSet_ReturnsCredentialIncompleteFailure()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, active: true, apiKey: null);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_INCOMPLETE");
    }

    // ── Missing downstream gateway token → failure ────────────────────────

    [Fact]
    public async Task ChargeAsync_WhenDownstreamGatewayTokenMissing_ReturnsDownstreamTokenMissingFailure()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        // No processor credential seeded
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_DOWNSTREAM_TOKEN_MISSING");
    }

    [Fact]
    public async Task ChargeAsync_WhenDownstreamGatewayTokenNotSet_ReturnsDownstreamTokenNotSetFailure()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        await SeedProcessorCredentialAsync(db, gatewayToken: null);   // row exists but no token
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_DOWNSTREAM_TOKEN_NOT_SET");
    }

    // ── Happy path: both tokens present → simulated success ──────────────

    [Fact]
    public async Task ChargeAsync_WhenAllTokensPresent_ReturnsSimulatedSuccess()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        await SeedProcessorCredentialAsync(db);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeTrue();
        result.Value!.GatewayTransactionId.Should().StartWith("simulated-spreedly-txn-");
        result.Value.Status.Should().Be("simulated_success");
    }

    [Fact]
    public async Task ChargeAsync_WhenAllTokensPresent_RawResponseContainsProcessor()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        await SeedProcessorCredentialAsync(db, CardProcessor.CheckoutEUR, "ENC:spreedly-gw-token-checkout-eur");
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var req = new GatewayChargeRequest
        {
            MemberId                  = "member-1",
            Amount                    = 99m,
            Currency                  = "USD",
            IsRecurring               = true,
            SpreedlyPaymentMethodToken = "spm_test_token_123",
            DownstreamProcessor       = CardProcessor.CheckoutEUR
        };
        var result = await svc.ChargeWithProcessorAsync(req, CardProcessor.CheckoutEUR);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RawResponse.Should().Contain("CheckoutEUR");
    }

    // ── Refund: both tokens present → success ─────────────────────────────

    [Fact]
    public async Task RefundAsync_WhenAllTokensPresent_ReturnsSuccess()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        await SeedProcessorCredentialAsync(db);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.RefundWithProcessorAsync("txn-123", 50m, CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeTrue();
    }

    [Fact]
    public async Task RefundAsync_WhenSpreedlyCredentialMissing_ReturnsFailure()
    {
        using var db  = TestDbContextFactory.Create();
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.RefundWithProcessorAsync("txn-123", 50m, CardProcessor.NmiSpreedly);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING");
    }

    // ── Request shape validation ──────────────────────────────────────────

    [Fact]
    public async Task ChargeAsync_RequestShape_ContainsMemberTokenAndDownstreamProcessor()
    {
        using var db  = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        await SeedProcessorCredentialAsync(db, CardProcessor.Shift4, "ENC:spreedly-gw-token-shift4");
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var req = new GatewayChargeRequest
        {
            MemberId                  = "member-42",
            Amount                    = 149.99m,
            Currency                  = "USD",
            IsRecurring               = true,
            SpreedlyPaymentMethodToken = "spm_shift4_member42",
            DownstreamProcessor       = CardProcessor.Shift4,
            NetworkTransactionId      = "ntxn_prior_456"
        };

        var result = await svc.ChargeWithProcessorAsync(req, CardProcessor.Shift4);

        result.IsSuccess.Should().BeTrue();
        result.Value!.GatewayTransactionId.Should().StartWith("simulated-spreedly-txn-");
    }

    // ── Spreedly decide el gateway (CardProcessor.SpreedlyWorkflow) ───────────

    private static GatewayChargeRequest PorWorkflow() => new()
    {
        MemberId                   = "member-7",
        Amount                     = 49.95m,
        Currency                   = "USD",
        IsRecurring                = true,
        SpreedlyPaymentMethodToken = "spm_workflow_member7",
        DownstreamProcessor        = CardProcessor.SpreedlyWorkflow
    };

    [Fact]
    public async Task Workflow_no_exige_gateway_token_de_procesador()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        // Ninguna fila de procesador: con el modo Rules esto sería SPREEDLY_DOWNSTREAM_TOKEN_MISSING.
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeAsync(PorWorkflow());

        result.IsSuccess.Should().BeTrue();
        result.Value!.GatewayTransactionId.Should().StartWith("simulated-spreedly-txn-", "sigue siendo un stub");
        result.Value.RawResponse.Should().Contain("SpreedlyWorkflow").And.Contain("\"workflow\":\"default\"");
    }

    [Fact]
    public async Task Workflow_con_workflow_key_lo_usa_y_lo_dice_en_el_log()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, workflowKey: "ENC:wf-key");
        var logger = new Mock<ILogger<SpreedlyCardGatewayService>>();
        var svc = new SpreedlyCardGatewayService(db, logger.Object, Opciones());

        var result = await svc.ChargeAsync(PorWorkflow());

        result.Value!.RawResponse.Should().Contain("\"workflow\":\"configured\"");
        logger.Verify(l => l.Log(LogLevel.Information, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("/v1/transactions/purchase.json")
                                       && v.ToString()!.Contains("workflow key of the Spreedly row")),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task Workflow_sigue_exigiendo_la_fila_Spreedly()
    {
        using var db = TestDbContextFactory.Create();
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.ChargeAsync(PorWorkflow());

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING");
    }

    [Fact]
    public async Task Workflow_sin_Environment_key_es_incompleto()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, apiKey: null);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        (await svc.ChargeAsync(PorWorkflow())).ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_INCOMPLETE");
    }

    [Fact]
    public async Task Devolver_un_cobro_por_Workflow_no_exige_gateway_token()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones());

        var result = await svc.RefundWithProcessorAsync("txn-wf", 10m, CardProcessor.SpreedlyWorkflow);

        result.IsSuccess.Should().BeTrue();
    }

    // ── Ambiente: las filas se buscan por (ServiceKey, Environment) ───────────

    [Fact]
    public async Task Solo_usa_la_fila_Spreedly_del_ambiente_configurado()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, environment: "Sandbox");
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones("Production"));

        var result = await svc.ChargeAsync(PorWorkflow());

        result.IsSuccess.Should().BeFalse("la fila de Sandbox no sirve para cobrar en Production");
        result.ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING");
    }

    [Fact]
    public async Task Con_las_dos_filas_elige_la_del_ambiente_aunque_la_otra_este_inactiva()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, active: false, environment: "Production");
        await SeedSpreedlyCredentialAsync(db, active: true,  environment: "Sandbox");

        (await new SpreedlyCardGatewayService(db, Logger(), Opciones("Sandbox")).ChargeAsync(PorWorkflow()))
            .IsSuccess.Should().BeTrue();
        (await new SpreedlyCardGatewayService(db, Logger(), Opciones("Production")).ChargeAsync(PorWorkflow()))
            .ErrorCode.Should().Be("SPREEDLY_CREDENTIAL_MISSING", "la de Production está inactiva");
    }

    [Fact]
    public async Task El_gateway_token_del_procesador_tambien_se_busca_en_el_ambiente()
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db, environment: "Sandbox");
        await SeedProcessorCredentialAsync(db, CardProcessor.CheckoutUS, "ENC:gw-prod", environment: "Production");
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones("Sandbox"));

        var result = await svc.ChargeWithProcessorAsync(MakeRequest(), CardProcessor.CheckoutUS);

        result.ErrorCode.Should().Be("SPREEDLY_DOWNSTREAM_TOKEN_MISSING", "el token de Production no vale en Sandbox");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Test")]
    public async Task Sin_ambiente_valido_no_se_cobra_ni_se_devuelve(string? ambiente)
    {
        using var db = TestDbContextFactory.Create();
        await SeedSpreedlyCredentialAsync(db);
        var svc = new SpreedlyCardGatewayService(db, Logger(), Opciones(ambiente));

        (await svc.ChargeAsync(PorWorkflow())).ErrorCode.Should().Be("SPREEDLY_ENVIRONMENT_NOT_CONFIGURED");
        (await svc.RefundWithProcessorAsync("txn", 1m, CardProcessor.SpreedlyWorkflow)).ErrorCode
            .Should().Be("SPREEDLY_ENVIRONMENT_NOT_CONFIGURED");
    }

    [Theory]
    [InlineData(null,         true,  "Sandbox")]
    [InlineData("  ",         true,  "Sandbox")]
    [InlineData(null,         false, null)]
    [InlineData("",           false, null)]
    [InlineData("production", false, "Production")]
    [InlineData(" Sandbox ",  true,  "Sandbox")]
    [InlineData("Prod",       false, "Prod")]
    public void El_ambiente_es_Sandbox_por_defecto_solo_en_Development(string? configurado, bool dev, string? esperado)
    {
        var resuelto = OpcionesSpreedly.Resolver(configurado, dev);

        resuelto.Should().Be(esperado);
        new OpcionesSpreedly { Environment = resuelto }.Configurado.Should().Be(esperado is "Sandbox" or "Production");
    }
}
