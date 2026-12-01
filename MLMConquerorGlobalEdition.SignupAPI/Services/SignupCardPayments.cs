namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// La tarjeta en el alta. Dos llaves, y las dos tienen que estar abiertas:
/// <list type="number">
/// <item>El interruptor del admin (GlobalParameters <c>Signup.CardEnabled</c>, ver
/// <see cref="MLMConquerorGlobalEdition.SharedKernel.Billing.InterruptoresDePagoDelAlta"/>), APAGADO por defecto y si
/// falta.</item>
/// <item>Una pasarela que cobra de verdad (<see cref="ISignupCardGateway.ChargesRealMoney"/>). Hoy la registrada es
/// el stub, que no cobra: con el interruptor encendido el alta con tarjeta se RECHAZA con
/// <see cref="GatewayNotChargingCode"/> y se registra el error. Nunca se activa una membresia sin cobro.</item>
/// </list>
/// Antes el interruptor estaba en appsettings (<c>Signup:CardEnabled</c>); desde el 30-nov-2026 lo decide el admin.
/// </summary>
public static class SignupCardPayments
{
    /// <summary>La tarjeta esta encendida pero la pasarela no cobra (stub o ninguna). 503, no se toco nada.</summary>
    public const string GatewayNotChargingCode = "CARD_GATEWAY_NOT_CHARGING";

    /// <summary>La pasarela rechazo el cobro. 402, el pedido sigue en Pending.</summary>
    public const string CardDeclinedCode = "CARD_DECLINED";

    /// <summary>La tarjeta se puede ofrecer y usar: interruptor encendido Y pasarela que cobra.</summary>
    public static bool IsUsable(bool encendida, ISignupCardGateway? gateway)
        => encendida && gateway is { ChargesRealMoney: true };
}
