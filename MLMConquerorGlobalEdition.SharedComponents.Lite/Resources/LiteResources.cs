namespace MLMConquerorGlobalEdition.SharedComponents.Lite.Resources;

/// <summary>
/// Marcador de los textos de la biblioteca ligera: <c>IStringLocalizer&lt;LiteResources&gt;</c> lee
/// <c>Resources/LiteResources.{cultura}.resx</c>, uno por cada uno de los nueve idiomas de la aplicacion
/// (en, es, pt, fr, de, zh, it, ko, ka).
/// </summary>
/// <remarks>
/// Aqui viven los textos del alta publica (claves <c>Signup.*</c>) y los del selector de idioma
/// (<c>Lang.*</c>, <c>Language.*</c>). Estan en esta biblioteca y no en <c>SharedResources</c> (la de los
/// portales) a proposito: el alta corre en WebAssembly y todo lo que referencia se descarga en el
/// navegador; <c>SharedResources</c> tiene mas de mil claves de los portales que el alta no usa.
/// Los textos de un portal NO van aqui.
/// </remarks>
public sealed class LiteResources { }
