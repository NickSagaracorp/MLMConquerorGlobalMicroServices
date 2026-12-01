using MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Repository.Services.Entrax;
using MLMConquerorGlobalEdition.Repository.Services.Signup;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SignupAPI.Controllers;
using MLMConquerorGlobalEdition.SignupAPI.Services.Entrax;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Entrax;

/// <summary>
/// <c>GET api/v1/signups/payment-options</c> dice a la pantalla del alta qué métodos dependen del admin y de lo
/// técnico: la tarjeta (interruptor Signup.CardEnabled y pasarela que cobra) y Entrax (Signup.EntraxEnabled, sus
/// países y credenciales listas). <c>payment-options/status</c> da el detalle a la pantalla del admin.
/// </summary>
public class OpcionesDePagoDelAltaTests
{
    private static EntraxSignupStatusService Servicio(
        ILectorDePagosDelAlta? pagos, ISignupCardGateway? pasarela = null, EntraxOptions? opciones = null)
        => new(InMemoryDbHelper.Create(), Mock.Of<IEntraxSignupSettlement>(), opciones ?? EscenarioEntrax.Opciones(),
               EscenarioEntrax.Reloj().Object, NullLogger<EntraxSignupStatusService>.Instance, pagos,
               // Por defecto una pasarela que cobra: el stub no ofrece la tarjeta nunca (TarjetaSinCobroRealTests).
               pasarela ?? new PasarelaDePrueba(aprueba: true));

    [Fact]
    public async Task Sin_la_opcion_la_tarjeta_va_apagada()
    {
        (await Servicio(null).GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
        (await Servicio(TarjetaDelAlta.SinOpcion()).GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Apagada_y_encendida_se_reflejan_tal_cual()
    {
        (await Servicio(TarjetaDelAlta.Apagada()).GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
        (await Servicio(TarjetaDelAlta.Encendida()).GetPaymentOptionsAsync()).CardEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Encendida_con_una_pasarela_que_no_cobra_no_se_ofrece_y_el_estado_dice_por_que()
    {
        var s = Servicio(TarjetaDelAlta.Encendida(), new StubSignupCardGateway());

        (await s.GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
        var e = await s.GetEstadoAsync();
        e.TarjetaEncendida.Should().BeTrue();
        e.PasarelaDeTarjetaCobra.Should().BeFalse();
        e.TarjetaOfrecida.Should().BeFalse();
    }

    [Fact]
    public async Task Entrax_apagado_en_el_admin_no_se_ofrece_en_ningun_pais()
        => (await Servicio(TarjetaDelAlta.Encendida()).GetPaymentOptionsAsync()).EntraxCountries.Should().BeEmpty();

    [Fact]
    public async Task Entrax_encendido_y_listo_da_sus_paises()
    {
        (await Servicio(PagosDelAltaFijos.ConEntrax()).GetPaymentOptionsAsync()).EntraxCountries.Should().Equal("RU");
        (await Servicio(PagosDelAltaFijos.ConEntrax("kz, BY")).GetPaymentOptionsAsync()).EntraxCountries.Should().Equal("KZ", "BY");
    }

    [Fact]
    public async Task Entrax_encendido_sin_credenciales_no_se_ofrece_y_el_estado_dice_por_que()
    {
        var s = Servicio(PagosDelAltaFijos.ConEntrax(), opciones: new EntraxOptions());

        (await s.GetPaymentOptionsAsync()).EntraxCountries.Should().BeEmpty();
        var e = await s.GetEstadoAsync();
        e.EntraxEncendido.Should().BeTrue();
        e.EntraxListo.Should().BeFalse();
        e.EntraxOfrecido.Should().BeFalse();
        e.PaisesEntrax.Should().Equal("RU");
    }

    [Fact]
    public async Task Con_el_simulador_el_estado_lo_dice()
    {
        var e = await Servicio(PagosDelAltaFijos.ConEntrax(), opciones: new EntraxOptions { UseFake = true }).GetEstadoAsync();

        e.EntraxSimulado.Should().BeTrue();
        e.EntraxOfrecido.Should().BeTrue();
    }

    [Fact]
    public async Task El_estado_para_el_admin_es_solo_para_administradores()
    {
        var estado = new Mock<IEntraxSignupStatusService>();
        estado.Setup(s => s.GetEstadoAsync(It.IsAny<CancellationToken>()))
              .ReturnsAsync(new EstadoDePagosDelAltaDto { TarjetaEncendida = true });
        var controlador = new EntraxSignupsController(Mock.Of<IEntraxCallbackProcessor>(), estado.Object,
            Mock.Of<IEntraxSignupSettlement>(), NullLogger<EntraxSignupsController>.Instance);

        (await controlador.GetPaymentOptionsStatus(default)).Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<ApiResponse<EstadoDePagosDelAltaDto>>()
            .Which.Data!.TarjetaEncendida.Should().BeTrue();

        var roles = typeof(EntraxSignupsController).GetMethod(nameof(EntraxSignupsController.GetPaymentOptionsStatus))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single().Roles!;
        roles.Split(',').Should().BeEquivalentTo("SuperAdmin", "Admin", "BillingManager");
        typeof(EntraxSignupsController).GetMethod(nameof(EntraxSignupsController.GetPaymentOptionsStatus))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), false)
            .Should().BeEmpty();
    }

    [Fact]
    public async Task La_respuesta_lleva_cardEnabled()
    {
        var estado = new Mock<IEntraxSignupStatusService>();
        estado.Setup(s => s.GetPaymentOptionsAsync(It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SignupPaymentOptionsDto { EntraxCountries = ["RU"], CardEnabled = false });
        var controlador = new EntraxSignupsController(Mock.Of<IEntraxCallbackProcessor>(), estado.Object,
            Mock.Of<IEntraxSignupSettlement>(), NullLogger<EntraxSignupsController>.Instance);

        var cuerpo = (await controlador.GetPaymentOptions(default)).Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<ApiResponse<SignupPaymentOptionsDto>>().Subject;

        var json = JsonSerializer.Serialize(cuerpo, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("data").GetProperty("cardEnabled").GetBoolean().Should().BeFalse();
        doc.RootElement.GetProperty("data").GetProperty("entraxCountries")[0].GetString().Should().Be("RU");
    }
}
