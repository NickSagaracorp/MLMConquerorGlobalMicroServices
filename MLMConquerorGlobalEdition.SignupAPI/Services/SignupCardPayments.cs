namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// La tarjeta en el alta. Dos llaves, y las dos tienen que estar abiertas:
/// <list type="number">
/// <item>El interruptor <c>Signup:CardEnabled</c>, APAGADO por defecto y si falta.</item>
/// <item>Una pasarela que cobra de verdad (<see cref="ISignupCardGateway.ChargesRealMoney"/>). Hoy la registrada es
/// el stub, que no cobra: con el interruptor encendido el alta con tarjeta se RECHAZA con
/// <see cref="GatewayNotChargingCode"/> y se registra el error. Nunca se activa una membresia sin cobro.</item>
/// </list>
/// Antes, con el interruptor encendido, CompleteSignup guardaba la tarjeta y activaba membresia y comisiones SIN
/// cobrar. No se enciende en produccion hasta que exista el cobro real con 3DS, igual que
/// <c>Billing:TokenPurchase:CardEnabled</c> en la compra de tokens.
/// </summary>
public static class SignupCardPayments
{
    public const string EnabledConfigKey = "Signup:CardEnabled";

    /// <summary>La tarjeta esta encendida pero la pasarela no cobra (stub o ninguna). 503, no se toco nada.</summary>
    public const string GatewayNotChargingCode = "CARD_GATEWAY_NOT_CHARGING";

    /// <summary>La pasarela rechazo el cobro. 402, el pedido sigue en Pending.</summary>
    public const string CardDeclinedCode = "CARD_DECLINED";

    public static bool IsEnabled(IConfiguration? configuration) => ClosedSwitch.IsOn(configuration, EnabledConfigKey);

    /// <summary>La tarjeta se puede ofrecer y usar: interruptor encendido Y pasarela que cobra.</summary>
    public static bool IsUsable(IConfiguration? configuration, ISignupCardGateway? gateway)
        => IsEnabled(configuration) && gateway is { ChargesRealMoney: true };
}
