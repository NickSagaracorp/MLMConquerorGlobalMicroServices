using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;

/// <summary>
/// El idioma de una pagina servida por un host web: se escribe una vez y lo usa cualquier portal
/// (hoy el alta publica; los portales con sesion conservan su cableado y comparten solo
/// <see cref="CookieDeIdioma"/>).
/// </summary>
/// <remarks>
/// Orden para decidir el idioma de una peticion:
/// <list type="number">
/// <item>La cookie de idioma (<see cref="CookieDeIdioma"/>), que escribe el selector de idioma.</item>
/// <item>El idioma del navegador (Accept-Language), si es uno de los nueve.</item>
/// <item>Ingles.</item>
/// </list>
/// Los nueve son los de <see cref="LanguageCodeMapper"/>.
/// </remarks>
public static class IdiomaDeLaPagina
{
    /// <summary>Ruta del selector de idioma: escribe la cookie y vuelve a la pagina.</summary>
    public const string CulturePath = "/culture";

    /// <summary>
    /// Las opciones de localizacion con los nueve idiomas. El idioma del navegador se acepta tambien
    /// en su variante regional (es-MX, pt-PT, zh-TW...) y se resuelve al de la aplicacion.
    /// </summary>
    public static RequestLocalizationOptions Opciones()
    {
        var supported = LanguageCodeMapper.SupportedCultureNames.ToArray();
        var options = new RequestLocalizationOptions()
            .SetDefaultCulture(LanguageCodeMapper.DefaultCultureName)
            .AddSupportedCultures(supported)
            .AddSupportedUICultures(supported);

        // Ya lleva QueryString, Cookie y Accept-Language. El de Accept-Language solo entiende
        // las culturas EXACTAS de la lista (es-ES) y no es-MX: se sustituye por uno que acepta la
        // variante regional.
        options.RequestCultureProviders.Clear();
        options.RequestCultureProviders.Add(new CookieRequestCultureProvider());
        options.RequestCultureProviders.Add(new CustomRequestCultureProvider(ctx =>
            Task.FromResult(DelNavegador(ctx.Request.Headers[HeaderNames.AcceptLanguage].ToString()))));
        return options;
    }

    /// <summary>
    /// La cultura (de las nueve) del primer idioma del navegador que la aplicacion soporta, o null.
    /// Respeta el orden de preferencia (q) del encabezado Accept-Language.
    /// </summary>
    public static ProviderCultureResult? DelNavegador(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)) return null;

        var preferidos = acceptLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Parsear)
            .Where(x => x.Tag.Length > 0 && x.Q > 0)
            .OrderByDescending(x => x.Q);

        foreach (var (tag, _) in preferidos)
        {
            var cultura = Soportada(tag);
            if (cultura is not null) return new ProviderCultureResult(cultura);
        }
        return null;
    }

    /// <summary>La cultura de las nueve que corresponde a una etiqueta de idioma (es, es-MX, ko-KR...), o null.</summary>
    public static string? Soportada(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var neutral = tag.Contains('-') ? tag[..tag.IndexOf('-')] : tag;

        // El codigo de la aplicacion para georgiano es "ge" y para coreano "kr" (ver LanguageCodeMapper):
        // aqui llegan etiquetas ISO del navegador (ka, ko), que son las que lleva la cultura.
        return LanguageCodeMapper.SupportedCultureNames.FirstOrDefault(c =>
            c.StartsWith(neutral + "-", StringComparison.OrdinalIgnoreCase));
    }

    private static (string Tag, double Q) Parsear(string item)
    {
        var partes = item.Split(';', 2, StringSplitOptions.TrimEntries);
        var q = 1.0;
        if (partes.Length == 2 && partes[1].StartsWith("q=", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(partes[1][2..], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            q = parsed;
        return (partes[0], q);
    }

    /// <summary>
    /// <c>GET /culture?culture=es-ES&amp;redirectUri=/ruta</c>: escribe la cookie de idioma y vuelve a la
    /// pagina. Solo acepta las nueve culturas y solo redirige a rutas del propio sitio. La comparten los
    /// portales y el alta, para que el selector de idioma sea el mismo en todos.
    /// </summary>
    /// <param name="defaultTarget">A donde volver si no llega un destino valido.</param>
    public static IEndpointConventionBuilder MapCultureEndpoint(this IEndpointRouteBuilder app, string defaultTarget = "/")
        => app.MapGet(CulturePath, (HttpContext ctx, string? culture, string? redirectUri) =>
        {
            var cultureName = Soportada(culture);
            if (cultureName is not null)
                CookieDeIdioma.Escribir(ctx.Response, cultureName);

            var target = defaultTarget;
            if (!string.IsNullOrWhiteSpace(redirectUri))
            {
                if (Uri.TryCreate(redirectUri, UriKind.Absolute, out var abs))
                    target = abs.PathAndQuery;
                else if (redirectUri.StartsWith('/') && !redirectUri.StartsWith("//") && !redirectUri.StartsWith("/\\"))
                    target = redirectUri;
            }
            return Results.LocalRedirect(target);
        });
}
