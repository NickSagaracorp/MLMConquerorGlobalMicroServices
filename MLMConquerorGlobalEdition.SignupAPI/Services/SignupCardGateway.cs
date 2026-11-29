using MLMConquerorGlobalEdition.SignupAPI.DTOs;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// La pasarela que cobra la tarjeta del alta. El alta con tarjeta solo puede activar si esta pasarela cobra
/// dinero de verdad (<see cref="ChargesRealMoney"/>) y el cobro del total del pedido se aprobo; si no, falla
/// cerrada (<see cref="SignupCardPayments.GatewayNotChargingCode"/>). Hoy la registrada es
/// <see cref="StubSignupCardGateway"/>: hasta que exista el cobro real con 3DS (Spreedly), la tarjeta del alta no
/// activa nada aunque se encienda <c>Signup:CardEnabled</c>.
/// </summary>
public interface ISignupCardGateway
{
    /// <summary>True solo en una pasarela que cobra de verdad. El stub devuelve false.</summary>
    bool ChargesRealMoney { get; }

    /// <summary>Cobra <paramref name="amount"/> del pedido del alta con la tarjeta tokenizada en el navegador.</summary>
    Task<SignupCardCharge> ChargeAsync(string orderId, decimal amount, CreditCardInfoDto card, CancellationToken ct);
}

/// <summary>Resultado del cobro: aprobado (con su transaccion) o rechazado (con el motivo).</summary>
public sealed record SignupCardCharge(bool Approved, string? TransactionId, string? DeclineReason);

/// <summary>
/// La pasarela de hoy: NO cobra. Existe para que el contenedor tenga algo que inyectar y para que el alta sepa
/// que no puede activar con tarjeta. Llamar a <see cref="ChargeAsync"/> es un error de programacion.
/// </summary>
public sealed class StubSignupCardGateway : ISignupCardGateway
{
    public bool ChargesRealMoney => false;

    public Task<SignupCardCharge> ChargeAsync(string orderId, decimal amount, CreditCardInfoDto card, CancellationToken ct)
        => throw new InvalidOperationException("The signup card gateway is a stub and does not charge cards.");
}
