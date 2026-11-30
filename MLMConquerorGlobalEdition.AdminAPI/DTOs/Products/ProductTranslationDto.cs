namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.Products;

/// <summary>La descripcion de un producto en un idioma (ISO 639-1: es, pt, fr, de, zh, it, ko, ka).</summary>
public class ProductTranslationDto
{
    public string LanguageCode { get; set; } = string.Empty;
    public string Description  { get; set; } = string.Empty;
    public DateTime? LastUpdateDate { get; set; }
    public string? LastUpdateBy { get; set; }
}

public class UpsertProductTranslationRequest
{
    public string Description { get; set; } = string.Empty;
}
