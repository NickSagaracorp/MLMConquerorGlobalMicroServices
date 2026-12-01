namespace MLMConquerorGlobalEdition.Domain.Enums;

public enum CardProcessor
{
    NmiSpreedly    = 1,
    NmiDirect      = 2,
    CheckoutEUR    = 3,
    CheckoutUS     = 4,
    CheckoutUsLlc  = 5,
    Shift4         = 6,
    StripeEms      = 7,

    /// <summary>
    /// Spreedly decide el gateway (Workflows de Spreedly). No es un procesador: es "lo manda Spreedly". Es el único
    /// paso del plan cuando GlobalParameters Billing.CardRouting = Spreedly (el modo por defecto); la compra va al
    /// endpoint de workflows sin gateway token.
    /// </summary>
    SpreedlyWorkflow = 8
}
