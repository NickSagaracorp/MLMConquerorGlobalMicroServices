using MLMConquerorGlobalEdition.Repository.Services.Signup;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MLMConquerorGlobalEdition.Billing.Services.Recurring;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Services.Crypto;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.Controllers;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Membership.Commands.UpgradeMembership;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.CompleteSignup;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Services.Entrax;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Entrax;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// CompleteSignup admite una lista cerrada de métodos (Token, Crypto, Entrax, y CreditCard solo con
/// Signup:CardEnabled). Cualquier otro valor —también uno que no está en el enum— es
/// <c>400 PAYMENT_METHOD_NOT_SUPPORTED</c> antes de cualquier efecto: un método nuevo no puede activar
/// por caer en la rama de "activar" sin que nadie lo haya decidido.
/// </summary>
public class MetodosAdmitidosEnElAltaTests
{
    [Theory]
    [InlineData(99)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Un_metodo_que_no_esta_en_la_lista_es_PAYMENT_METHOD_NOT_SUPPORTED_y_no_toca_nada(int metodo)
    {
        await using var db = InMemoryDbHelper.Create();
        await EscenarioEntrax.SembrarAltaAsync(db);
        var s3 = new Mock<IS3FileService>();
        var patrocinio = new Mock<ISponsorBonusService>();
        var handler = new CompleteSignupHandler(
            db, EscenarioEntrax.Reloj().Object, s3.Object,
            EscenarioEntrax.Usuarios(EscenarioEntrax.UsuarioInactivo()).Object, Mock.Of<IJwtService>(),
            Mock.Of<IEncryptionService>(), Mock.Of<ITokenRedemptionService>(),
            new SignupActivationService(db, patrocinio.Object, Mock.Of<IFastStartBonusService>(),
                Mock.Of<IRecurringBillingEnrollmentService>()),
            Mock.Of<ICryptoDepositAddressReader>(), new PuertaDeFondosDePrueba(db),
            pagosDelAlta: TarjetaDelAlta.Encendida(), cardGateway: new PasarelaDePrueba(aprueba: true));

        var r = await handler.Handle(new CompleteSignupCommand(EscenarioEntrax.OrderId, new CompleteSignupRequest
        {
            PaymentMethod                 = (PaymentMethodType)metodo,
            CheckoutScreenshotBase64      = Convert.ToBase64String([1, 2, 3]),
            CheckoutScreenshotContentType = "image/png"
        }), default);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("PAYMENT_METHOD_NOT_SUPPORTED");
        r.ErrorCode.Should().Be(CompleteSignupHandler.PaymentMethodNotSupportedCode);
        db.ChangeTracker.Clear();
        (await db.Orders.SingleAsync()).Status.Should().Be(OrderStatus.Pending);
        (await db.MemberProfiles.SingleAsync()).Status.Should().Be(MemberAccountStatus.Pending);
        (await db.MemberStatistics.CountAsync()).Should().Be(0);
        s3.VerifyNoOtherCalls();
        patrocinio.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task El_controlador_responde_400_con_el_codigo()
    {
        var mediator = new Mock<IMediator>();
        mediator.Setup(x => x.Send(It.IsAny<CompleteSignupCommand>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Result<SignupResponse>.Failure(CompleteSignupHandler.PaymentMethodNotSupportedCode, "x"));
        var controller = new SignupsController(mediator.Object, Mock.Of<IFraudFingerprintService>());

        var r = (await controller.CompleteSignup(EscenarioEntrax.OrderId,
                new CompleteSignupRequest { PaymentMethod = (PaymentMethodType)99 }, default))
            .Should().BeAssignableTo<ObjectResult>().Subject;

        r.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        r.Value.Should().BeOfType<ApiResponse<SignupResponse>>()
         .Which.ErrorCode.Should().Be(TokenPurchaseErrors.PaymentMethodNotSupported);
    }

    // ── Los interruptores desde el entorno y su inyección ───────────────────

    [Fact]
    public void La_variable_de_entorno_enciende_la_subida_de_nivel()
    {
        // La subida de nivel sigue en la configuración; la tarjeta y Entrax del alta pasaron al admin.
        const string subida = "Membership__UpgradeEnabled";
        var antes = Environment.GetEnvironmentVariable(subida);
        try
        {
            Environment.SetEnvironmentVariable(subida, "true");
            MembershipUpgrades.IsEnabled(new ConfigurationBuilder().AddEnvironmentVariables().Build()).Should().BeTrue();

            Environment.SetEnvironmentVariable(subida, null);
            MembershipUpgrades.IsEnabled(new ConfigurationBuilder().AddEnvironmentVariables().Build()).Should().BeFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable(subida, antes);
        }
    }

    /// <summary>
    /// El contenedor solo inyecta lo que el constructor pide: sin el lector de los interruptores del admin, la
    /// tarjeta y Entrax quedarían apagados para siempre (falla cerrada, pero no se podrían encender). Cada tipo
    /// tiene un único constructor público, el que usa el contenedor.
    /// </summary>
    [Theory]
    [InlineData(typeof(CompleteSignupHandler))]
    [InlineData(typeof(EntraxSignupStatusService))]
    [InlineData(typeof(EntraxSignupCheckout))]
    public void El_contenedor_les_inyecta_los_interruptores_del_admin(Type tipo)
    {
        var constructores = tipo.GetConstructors();
        constructores.Should().ContainSingle();
        constructores[0].GetParameters().Should().Contain(p => p.ParameterType == typeof(ILectorDePagosDelAlta));
    }

    [Fact]
    public void La_subida_de_nivel_sigue_recibiendo_la_configuracion()
    {
        var constructores = typeof(UpgradeMembershipHandler).GetConstructors();
        constructores.Should().ContainSingle();
        constructores[0].GetParameters().Should().Contain(p => p.ParameterType == typeof(IConfiguration));
    }

    [Fact]
    public void SignupAPI_registra_el_lector_de_los_interruptores()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        var program = File.ReadAllText(Path.Combine(dir!.FullName, "MLMConquerorGlobalEdition.SignupAPI", "Program.cs"));

        program.Should().MatchRegex(@"AddScoped<[\w.]*ILectorDePagosDelAlta,\s*[\w.]*LectorDePagosDelAlta>");
    }
}
