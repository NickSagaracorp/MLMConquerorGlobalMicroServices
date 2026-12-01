using MLMConquerorGlobalEdition.Repository.Services.Signup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Billing.Services.Recurring;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Crypto;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.CompleteSignup;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Services.Entrax;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Entrax;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// La tarjeta del alta falla cerrada: aunque <c>Signup:CardEnabled</c> este encendido, si la pasarela es el stub
/// (no cobra) el alta con tarjeta se rechaza con <c>CARD_GATEWAY_NOT_CHARGING</c>, se registra el error y no se toca
/// nada. Nunca se activa una membresia sin cobro. Con una pasarela que cobra, se cobra el total del pedido ANTES de
/// activar; un cobro rechazado no activa.
/// </summary>
public class TarjetaSinCobroRealTests
{
    private sealed record Montaje(CompleteSignupHandler Handler, Mock<ISponsorBonusService> Patrocinio, Mock<IErrorTrackingService> Errores);

    private static Montaje Montar(AppDbContext db, ILectorDePagosDelAlta config, ISignupCardGateway? pasarela)
    {
        var patrocinio = new Mock<ISponsorBonusService>();
        var errores = new Mock<IErrorTrackingService>();
        var jwt = new Mock<IJwtService>();
        jwt.Setup(j => j.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<bool>()))
           .Returns("access");
        jwt.Setup(j => j.GenerateRefreshToken()).Returns("refresh");
        var cifrado = new Mock<IEncryptionService>();
        cifrado.Setup(e => e.Encrypt(It.IsAny<string>())).Returns<string>(v => "enc:" + v);

        var handler = new CompleteSignupHandler(
            db, EscenarioEntrax.Reloj().Object, Mock.Of<IS3FileService>(),
            EscenarioEntrax.Usuarios(EscenarioEntrax.UsuarioInactivo()).Object, jwt.Object,
            cifrado.Object, Mock.Of<ITokenRedemptionService>(),
            new SignupActivationService(db, patrocinio.Object, Mock.Of<IFastStartBonusService>(),
                Mock.Of<IRecurringBillingEnrollmentService>()),
            Mock.Of<ICryptoDepositAddressReader>(), new PuertaDeFondosDePrueba(db),
            pagosDelAlta: config, cardGateway: pasarela, errorTracking: errores.Object);
        return new Montaje(handler, patrocinio, errores);
    }

    private static CompleteSignupRequest ConTarjeta() => new()
    {
        PaymentMethod = PaymentMethodType.CreditCard,
        CreditCard = new CreditCardInfoDto
        {
            Last4 = "4242", First6 = "411111", CardBrand = "Visa", ExpiryMonth = 12, ExpiryYear = 2030,
            Gateway = "spreedly", GatewayToken = "tok", CardToken = "pm"
        }
    };

    private static async Task NadaTocadoAsync(AppDbContext db)
    {
        db.ChangeTracker.Clear();
        (await db.Orders.SingleAsync()).Status.Should().Be(OrderStatus.Pending);
        (await db.MemberProfiles.SingleAsync()).Status.Should().Be(MemberAccountStatus.Pending);
        (await db.MembershipSubscriptions.SingleAsync()).SubscriptionStatus.Should().Be(MembershipStatus.Pending);
        (await db.CreditCards.CountAsync()).Should().Be(0);
        (await db.CommissionEarnings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Encendida_con_la_pasarela_stub_se_rechaza_y_se_registra_el_error()
    {
        await using var db = InMemoryDbHelper.Create();
        await EscenarioEntrax.SembrarAltaAsync(db);
        var m = Montar(db, TarjetaDelAlta.Encendida(), new StubSignupCardGateway());

        var r = await m.Handler.Handle(new CompleteSignupCommand(EscenarioEntrax.OrderId, ConTarjeta()), default);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be(SignupCardPayments.GatewayNotChargingCode);
        await NadaTocadoAsync(db);
        m.Patrocinio.VerifyNoOtherCalls();
        m.Errores.Verify(e => e.TrackAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            SignupCardPayments.GatewayNotChargingCode, It.IsAny<Exception>(), It.IsAny<string?>(), It.IsAny<string?>(),
            It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Encendida_sin_pasarela_registrada_tambien_se_rechaza()
    {
        await using var db = InMemoryDbHelper.Create();
        await EscenarioEntrax.SembrarAltaAsync(db);
        var m = Montar(db, TarjetaDelAlta.Encendida(), pasarela: null);

        var r = await m.Handler.Handle(new CompleteSignupCommand(EscenarioEntrax.OrderId, ConTarjeta()), default);

        r.ErrorCode.Should().Be(SignupCardPayments.GatewayNotChargingCode);
        await NadaTocadoAsync(db);
    }

    [Fact]
    public async Task Con_una_pasarela_que_cobra_se_cobra_el_total_antes_de_activar()
    {
        await using var db = InMemoryDbHelper.Create();
        await EscenarioEntrax.SembrarAltaAsync(db);
        var total = (await db.Orders.AsNoTracking().SingleAsync()).TotalAmount;
        var pasarela = new PasarelaDePrueba(aprueba: true);
        var m = Montar(db, TarjetaDelAlta.Encendida(), pasarela);

        var r = await m.Handler.Handle(new CompleteSignupCommand(EscenarioEntrax.OrderId, ConTarjeta()), default);

        r.IsSuccess.Should().BeTrue();
        pasarela.Cobros.Should().ContainSingle().Which.Should().Be((EscenarioEntrax.OrderId, total));
        (await db.Orders.AsNoTracking().SingleAsync()).Status.Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task Un_cobro_rechazado_no_activa()
    {
        await using var db = InMemoryDbHelper.Create();
        await EscenarioEntrax.SembrarAltaAsync(db);
        var m = Montar(db, TarjetaDelAlta.Encendida(), new PasarelaDePrueba(aprueba: false));

        var r = await m.Handler.Handle(new CompleteSignupCommand(EscenarioEntrax.OrderId, ConTarjeta()), default);

        r.ErrorCode.Should().Be(SignupCardPayments.CardDeclinedCode);
        await NadaTocadoAsync(db);
        m.Patrocinio.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task La_pantalla_no_ofrece_la_tarjeta_si_la_pasarela_no_cobra()
    {
        EntraxSignupStatusService Servicio(ISignupCardGateway? pasarela) =>
            new(InMemoryDbHelper.Create(), Mock.Of<IEntraxSignupSettlement>(), EscenarioEntrax.Opciones(),
                EscenarioEntrax.Reloj().Object, NullLogger<EntraxSignupStatusService>.Instance, TarjetaDelAlta.Encendida(), pasarela);

        (await Servicio(new StubSignupCardGateway()).GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
        (await Servicio(null).GetPaymentOptionsAsync()).CardEnabled.Should().BeFalse();
        (await Servicio(new PasarelaDePrueba(true)).GetPaymentOptionsAsync()).CardEnabled.Should().BeTrue();
    }

    [Fact]
    public void La_pasarela_registrada_hoy_es_el_stub_y_no_cobra()
        => new StubSignupCardGateway().ChargesRealMoney.Should().BeFalse();
}

/// <summary>Una pasarela que cobra de verdad, para las pruebas.</summary>
internal sealed class PasarelaDePrueba(bool aprueba) : ISignupCardGateway
{
    public List<(string OrderId, decimal Amount)> Cobros { get; } = [];

    public bool ChargesRealMoney => true;

    public Task<SignupCardCharge> ChargeAsync(string orderId, decimal amount, CreditCardInfoDto card, CancellationToken ct)
    {
        Cobros.Add((orderId, amount));
        return Task.FromResult(aprueba
            ? new SignupCardCharge(true, "txn-1", null)
            : new SignupCardCharge(false, null, "declined"));
    }
}
