namespace MLMConquerorGlobalEdition.SignupAPI.DTOs;

public class ProductDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ImageUrl { get; set; }
    public string? ThemeClass { get; set; }
    /// <summary>
    /// Lo que se cobra hoy por este producto en el alta: <see cref="SetupFee"/> + <see cref="MonthlyFee"/>
    /// (alta + primera mensualidad), lo mismo que suma el pedido en la fase 2.
    /// </summary>
    public decimal Price { get; set; }

    /// <summary>Cuota de alta (una sola vez).</summary>
    public decimal SetupFee { get; set; }

    /// <summary>Mensualidad: la primera va en el total de hoy y es lo que se renueva cada mes.</summary>
    public decimal MonthlyFee { get; set; }
    public string? Sku { get; set; }
    public bool CorporateFee { get; set; }
    public bool JoinPageMembership { get; set; }
    public int? MembershipLevelId { get; set; }
}
