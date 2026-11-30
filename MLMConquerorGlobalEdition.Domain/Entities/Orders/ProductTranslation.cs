using MLMConquerorGlobalEdition.Domain.Entities.General;

namespace MLMConquerorGlobalEdition.Domain.Entities.Orders;

/// <summary>
/// La descripcion de un <see cref="Product"/> en otro idioma: quien no lee ingles tiene que saber que compra.
/// Una fila por (ProductId, LanguageCode), indice unico. El nombre del producto no se traduce (decision de
/// Nick, 30-nov-2026): son nombres de marca. Si un idioma no tiene fila, se muestra la descripcion en ingles
/// del producto. Se editan en el admin (Productos, boton Traducciones).
/// </summary>
public class ProductTranslation : AuditChangesIntKey
{
    public string ProductId { get; set; } = string.Empty;

    /// <summary>ISO 639-1 en minusculas (es, pt, fr, de, zh, it, ko, ka), como las traducciones de concursos.</summary>
    public string LanguageCode { get; set; } = string.Empty;

    /// <summary>HTML saneado, como <see cref="Product.Description"/>.</summary>
    public string Description { get; set; } = string.Empty;

    public Product? Product { get; set; }
}
