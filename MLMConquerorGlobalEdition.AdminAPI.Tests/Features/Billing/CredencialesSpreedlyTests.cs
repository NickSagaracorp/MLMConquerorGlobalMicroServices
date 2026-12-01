using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Billing;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using IEncryptionService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.IEncryptionService;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.Billing;

/// <summary>
/// Credenciales de Spreedly desde Billing -> Credentials: la fila "Spreedly" guarda Environment key,
/// Access secret y SCA provider key en las columnas que dice <see cref="CredencialesSpreedly"/>; las filas
/// de procesadores aceptan el gateway token de Spreedly; todo se guarda cifrado y el API solo responde
/// "cargado / no cargado", nunca el valor.
/// </summary>
public class CredencialesSpreedlyTests
{
    private static readonly string[] SecretosEnClaro =
        { "env-key-claro", "access-secret-claro", "sca-key-claro", "gw-token-claro", "gw-token-nuevo" };

    /// <summary>Cifrado falso pero reconocible: "ENC:" + el texto al reves.</summary>
    private static IEncryptionService Cifrado()
    {
        var mock = new Mock<IEncryptionService>();
        mock.Setup(c => c.Encrypt(It.IsAny<string>()))
            .Returns<string>(s => "ENC:" + new string(s.Reverse().ToArray()));
        return mock.Object;
    }

    private static AdminBillingGatewayController Controlador(AppDbContext db) =>
        new(db, new NoOpCacheService(), Cifrado())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

    private static string Cifrar(string s) => "ENC:" + new string(s.Reverse().ToArray());

    private static AdminBillingGatewayController.ApiCredentialMetadataDto Metadata(IActionResult r)
    {
        var ok = r.Should().BeOfType<OkObjectResult>().Subject;
        var body = ok.Value.Should().BeOfType<ApiResponse<AdminBillingGatewayController.ApiCredentialMetadataDto>>().Subject;
        body.Success.Should().BeTrue();
        return body.Data!;
    }

    private static void NingunSecretoEnLaRespuesta(IActionResult r)
    {
        var json = JsonSerializer.Serialize((r as ObjectResult)?.Value);
        foreach (var s in SecretosEnClaro)
        {
            json.Should().NotContain(s);
            json.Should().NotContain(Cifrar(s));
        }
    }

    [Fact]
    public async Task Fila_Spreedly_guarda_sus_tres_campos_cifrados_en_las_columnas_del_mapeo()
    {
        using var db = InMemoryDbHelper.Create();
        var api = Controlador(db);

        var put = await api.UpsertCredential(CredencialesSpreedly.ServiceKey,
            new AdminBillingGatewayController.UpsertCredentialRequest(
                "Sandbox", "https://core.spreedly.com", true,
                ApiKey: "env-key-claro", SecretKey: "access-secret-claro", MerchantId: null,
                AdditionalSecret: "sca-key-claro"));
        put.Should().BeOfType<OkObjectResult>();
        NingunSecretoEnLaRespuesta(put);

        var fila = await db.ApiCredentials.SingleAsync(c => c.ServiceKey == "Spreedly");
        fila.Environment.Should().Be("Sandbox");
        CredencialesSpreedly.EnvironmentKeyCifrada(fila).Should().Be(Cifrar("env-key-claro"));
        CredencialesSpreedly.AccessSecretCifrado(fila).Should().Be(Cifrar("access-secret-claro"));
        CredencialesSpreedly.ScaProviderKeyCifrada(fila).Should().Be(Cifrar("sca-key-claro"));
        fila.MerchantIdEncrypted.Should().BeNull();
        fila.SpreedlyGatewayTokenEncrypted.Should().BeNull();

        var get = await api.GetCredential(CredencialesSpreedly.ServiceKey, "Sandbox");
        var meta = Metadata(get);
        meta.HasApiKey.Should().BeTrue();
        meta.HasSecretKey.Should().BeTrue();
        meta.HasAdditionalSecret.Should().BeTrue();
        meta.HasMerchantId.Should().BeFalse();
        meta.HasSpreedlyGatewayToken.Should().BeFalse();
        NingunSecretoEnLaRespuesta(get);

        CredencialesSpreedly.Faltantes(meta.ServiceKey, meta.HasApiKey, meta.HasSecretKey,
            meta.HasAdditionalSecret, meta.HasSpreedlyGatewayToken).Should().BeEmpty();
    }

    [Fact]
    public async Task Gateway_token_de_un_procesador_se_guarda_cifrado_y_el_metadata_solo_dice_que_esta()
    {
        using var db = InMemoryDbHelper.Create();
        var api = Controlador(db);

        var put = await api.UpsertCredential("CheckoutUS",
            new AdminBillingGatewayController.UpsertCredentialRequest(
                "Sandbox", null, true, null, null, null, SpreedlyGatewayToken: "gw-token-claro"));
        put.Should().BeOfType<OkObjectResult>();
        NingunSecretoEnLaRespuesta(put);

        var fila = await db.ApiCredentials.SingleAsync(c => c.ServiceKey == "CheckoutUS");
        fila.SpreedlyGatewayTokenEncrypted.Should().Be(Cifrar("gw-token-claro"));
        fila.SpreedlyGatewayTokenEncrypted.Should().StartWith("ENC:");

        var get = await api.GetCredential("CheckoutUS", "Sandbox");
        Metadata(get).HasSpreedlyGatewayToken.Should().BeTrue();
        NingunSecretoEnLaRespuesta(get);
    }

    [Fact]
    public async Task Rotar_el_gateway_token_lo_reemplaza_y_dejarlo_vacio_lo_conserva()
    {
        using var db = InMemoryDbHelper.Create();
        var api = Controlador(db);

        await api.UpsertCredential("NmiSpreedly", new AdminBillingGatewayController.UpsertCredentialRequest(
            "Sandbox", null, true, null, null, null, SpreedlyGatewayToken: "gw-token-claro"));
        await api.UpsertCredential("NmiSpreedly", new AdminBillingGatewayController.UpsertCredentialRequest(
            "Sandbox", null, true, null, null, null, SpreedlyGatewayToken: "gw-token-nuevo"));

        (await db.ApiCredentials.SingleAsync(c => c.ServiceKey == "NmiSpreedly"))
            .SpreedlyGatewayTokenEncrypted.Should().Be(Cifrar("gw-token-nuevo"));

        // Editar otra cosa sin re-tipear el token no lo borra.
        await api.UpsertCredential("NmiSpreedly", new AdminBillingGatewayController.UpsertCredentialRequest(
            "Sandbox", "https://otra.url", null, null, null, null, SpreedlyGatewayToken: "  "));

        (await db.ApiCredentials.SingleAsync(c => c.ServiceKey == "NmiSpreedly"))
            .SpreedlyGatewayTokenEncrypted.Should().Be(Cifrar("gw-token-nuevo"));
    }

    [Fact]
    public async Task Gateway_token_en_una_fila_que_no_va_por_Spreedly_se_rechaza()
    {
        using var db = InMemoryDbHelper.Create();
        var api = Controlador(db);

        foreach (var key in new[] { CredencialesSpreedly.ServiceKey, "PayQuickerV2" })
        {
            var r = await api.UpsertCredential(key, new AdminBillingGatewayController.UpsertCredentialRequest(
                "Sandbox", null, true, null, null, null, SpreedlyGatewayToken: "gw-token-claro"));

            r.Should().BeOfType<BadRequestObjectResult>();
        }

        (await db.ApiCredentials.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Gateway_token_con_prefijo_ENC_se_rechaza()
    {
        using var db = InMemoryDbHelper.Create();

        var r = await Controlador(db).UpsertCredential("CheckoutUS", new AdminBillingGatewayController.UpsertCredentialRequest(
            "Sandbox", null, true, null, null, null, SpreedlyGatewayToken: "ENC:ya-cifrado"));

        r.Should().BeOfType<BadRequestObjectResult>();
        (await db.ApiCredentials.CountAsync()).Should().Be(0);
    }

    [Fact]
    public void Faltantes_de_la_fila_Spreedly_usan_los_nombres_de_Spreedly()
    {
        CredencialesSpreedly.Faltantes("Spreedly", tieneApiKey: true, tieneSecretKey: false,
                tieneAdditionalSecret: false, tieneGatewayToken: false)
            .Should().Equal("Access secret", "SCA provider key");

        CredencialesSpreedly.Faltantes("Spreedly", false, false, false, false)
            .Should().Equal("Environment key", "Access secret", "SCA provider key");
    }

    [Fact]
    public void Faltantes_de_un_procesador_por_Spreedly_es_solo_el_gateway_token()
    {
        CredencialesSpreedly.Faltantes("CheckoutUS", true, true, true, tieneGatewayToken: false)
            .Should().Equal("Spreedly gateway token");
        CredencialesSpreedly.Faltantes("CheckoutUS", false, false, false, tieneGatewayToken: true)
            .Should().BeEmpty();

        // Servicios que no son de Spreedly: sin indicador.
        CredencialesSpreedly.Faltantes("PayQuickerV2", false, false, false, false).Should().BeEmpty();
    }

    [Fact]
    public void Los_procesadores_por_Spreedly_son_todos_los_del_enum_menos_SpreedlyWorkflow_y_la_cuenta_no_es_uno()
    {
        CredencialesSpreedly.ProcesadoresPorSpreedly.Should()
            .BeEquivalentTo(Enum.GetNames<Domain.Enums.CardProcessor>().Where(n => n != "SpreedlyWorkflow"));
        CredencialesSpreedly.VaPorSpreedly("SpreedlyWorkflow").Should().BeFalse("Spreedly decide el gateway: no hay gateway token");
        CredencialesSpreedly.VaPorSpreedly("Spreedly").Should().BeFalse();
        CredencialesSpreedly.VaPorSpreedly("PayQuickerV1").Should().BeFalse();
        CredencialesSpreedly.VaPorSpreedly("NmiSpreedly").Should().BeTrue();
    }

    [Fact]
    public void El_workflow_key_va_en_MerchantId_de_la_fila_Spreedly_y_no_falta_nunca()
    {
        CredencialesSpreedly.ColumnaWorkflowKey.Should().Be(nameof(ApiCredential.MerchantIdEncrypted));
        CredencialesSpreedly.RotuloWorkflowKey.Should().Be("Workflow key (optional)");
        CredencialesSpreedly.AyudaWorkflowKey.Should().Be("Leave empty to use the Default Workflow of the Spreedly environment");
        CredencialesSpreedly.WorkflowKeyCifrada(new ApiCredential { MerchantIdEncrypted = "ENC:wf" }).Should().Be("ENC:wf");

        // Con todo lo obligatorio cargado y sin workflow key, no falta nada: es opcional.
        CredencialesSpreedly.Faltantes("Spreedly", true, true, true, false).Should().BeEmpty();
    }

    [Fact]
    public async Task El_workflow_key_se_guarda_cifrado_en_MerchantId_y_el_API_solo_dice_si_esta()
    {
        using var db = InMemoryDbHelper.Create();
        var api = Controlador(db);

        await api.UpsertCredential("Spreedly", new AdminBillingGatewayController.UpsertCredentialRequest(
            "Sandbox", null, true, ApiKey: "env-key-claro", SecretKey: null, MerchantId: "wf-key-claro"));

        (await db.ApiCredentials.SingleAsync()).MerchantIdEncrypted.Should().Be(Cifrar("wf-key-claro"));
        var r = await api.GetCredential("Spreedly", "Sandbox");
        Metadata(r).HasMerchantId.Should().BeTrue();
        System.Text.Json.JsonSerializer.Serialize((r as ObjectResult)?.Value).Should().NotContain("wf-key-claro");
    }
}
