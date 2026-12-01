namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.CardRouting;

/// <summary>Quién rutea los cobros con tarjeta (GlobalParameters Billing.CardRouting), con el último cambio.</summary>
public sealed class CardRoutingDto
{
    /// <summary>"Spreedly" (Spreedly decide el gateway, por defecto) o "Rules" (motor de ruteo propio).</summary>
    public string    Mode           { get; set; } = string.Empty;
    public DateTime? LastUpdateDate { get; set; }
    public string?   LastUpdateBy   { get; set; }
}

public sealed class UpdateCardRoutingRequest
{
    /// <summary>"Spreedly" o "Rules". Cualquier otro valor es 400.</summary>
    public string? Mode { get; set; }
}
