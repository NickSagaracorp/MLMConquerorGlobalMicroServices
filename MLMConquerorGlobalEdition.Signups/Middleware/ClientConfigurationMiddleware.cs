using System.Text.Json;
using Microsoft.AspNetCore.Localization;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedComponents.Lite;

namespace MLMConquerorGlobalEdition.Signups.Middleware;

/// <summary>
/// Sirve el <c>appsettings.json</c> del cliente WebAssembly desde la configuración del servidor, en
/// vez del archivo fijo de <c>Signups.Client/wwwroot</c>. Así la misma imagen sirve en desarrollo,
/// en Docker local y en EKS: la dirección de SignupAPI que usa el navegador se pone al arrancar.
/// <para>
/// El navegador habla directo con SignupAPI, así que necesita su dirección PÚBLICA
/// (<see cref="PublicUrlKey"/>). <c>SignupApiBaseUrl</c> es la que usa el servidor para el prerender
/// y en un clúster es la interna; solo se usa para el navegador si no hay dirección pública.
/// </para>
/// <para>
/// También lleva el IDIOMA de la petición (clave <see cref="CulturaDelCliente.ConfigurationKey"/>): el que
/// decidió <c>UseRequestLocalization</c> (cookie de idioma, si no el del navegador, si no inglés). El
/// WebAssembly no puede leer esa cookie —es <c>HttpOnly</c>— y por eso se la damos aquí; el cliente la
/// aplica antes de pintar. Como cambia por persona, la respuesta no se comparte entre cachés (<c>Vary</c>).
/// </para>
/// </summary>
public sealed class ClientConfigurationMiddleware
{
    public const string RequestPath   = "/appsettings.json";
    public const string PublicUrlKey  = "SignupApiPublicUrl";
    public const string ServerUrlKey  = "SignupApiBaseUrl";
    public const string DefaultUrl    = "https://localhost:7005";

    private readonly RequestDelegate _next;
    private readonly string _url;

    public ClientConfigurationMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;

        var url = configuration[PublicUrlKey];
        if (string.IsNullOrWhiteSpace(url)) url = configuration[ServerUrlKey];
        if (string.IsNullOrWhiteSpace(url)) url = DefaultUrl;

        _url = url.Trim();
    }

    /// <summary>El cuerpo de esta petición: la dirección de SignupAPI y el idioma que ya decidió el servidor.</summary>
    private byte[] Body(HttpContext context)
    {
        var uiCulture = context.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name;
        var culture   = LanguageCodeMapper.ToCultureName(LanguageCodeMapper.ToAppCode(uiCulture));
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            [ServerUrlKey]                       = _url,
            [CulturaDelCliente.ConfigurationKey] = culture
        });
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && request.Path.Equals(RequestPath, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode  = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            // El idioma sale de la cookie y de Accept-Language: ninguna caché compartida debe servir esta
            // respuesta a otra persona.
            context.Response.Headers.Vary = "Cookie, Accept-Language";
            var body = Body(context);
            context.Response.ContentLength = body.Length;
            if (HttpMethods.IsGet(request.Method))
                await context.Response.Body.WriteAsync(body, context.RequestAborted);
            return;
        }

        await _next(context);
    }
}

public static class ClientConfigurationExtensions
{
    /// <summary>Va delante de los estáticos: si no, se serviría el archivo fijo del cliente.</summary>
    public static IApplicationBuilder UseClientConfiguration(this IApplicationBuilder app)
        => app.UseMiddleware<ClientConfigurationMiddleware>();
}
