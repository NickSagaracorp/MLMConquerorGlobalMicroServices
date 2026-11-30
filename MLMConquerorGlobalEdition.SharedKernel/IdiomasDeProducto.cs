namespace MLMConquerorGlobalEdition.SharedKernel;

/// <summary>
/// Los idiomas en que se traduce la descripcion de un producto (tabla ProductTranslations): los ocho de la
/// aplicacion que no son ingles, con su codigo ISO 639-1 (es, pt, fr, de, zh, it, ko, ka), el mismo que usan
/// las traducciones de concursos. El ingles es la descripcion del propio producto.
/// </summary>
public static class IdiomasDeProducto
{
    /// <summary>Los ocho idiomas que llevan traduccion, en el orden del selector de idioma.</summary>
    public static IReadOnlyList<string> Traducibles { get; } =
        LanguageCodeMapper.SupportedCultureNames
            .Select(c => c[..c.IndexOf('-')].ToLowerInvariant())
            .Where(c => c != "en")
            .ToArray();

    /// <summary>
    /// El codigo ISO de traduccion para un idioma pedido (es, es-MX, ko-KR, y tambien los codigos de la
    /// aplicacion kr y ge), o null si es ingles o no es uno de los nueve: en ese caso se usa la descripcion
    /// del producto.
    /// </summary>
    public static string? Normalizar(string? idioma)
    {
        if (string.IsNullOrWhiteSpace(idioma)) return null;
        var t = idioma.Trim();
        var neutral = (t.Contains('-') ? t[..t.IndexOf('-')] : t).ToLowerInvariant();
        neutral = neutral switch { "kr" => "ko", "ge" => "ka", _ => neutral };
        return Traducibles.Contains(neutral) ? neutral : null;
    }
}
