using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using MLMConquerorGlobalEdition.SharedComponents.Lite;
using MLMConquerorGlobalEdition.SharedComponents.Lite.Resources;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Server.Hosting;
using MLMConquerorGlobalEdition.Signups.Client.Localization;
using MLMConquerorGlobalEdition.Signups.Client.Payments;
using MLMConquerorGlobalEdition.Signups.Middleware;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Localizacion;

/// <summary>
/// Como se decide y se aplica el idioma del alta: servidor (cookie, navegador, ingles), el
/// appsettings.json del cliente, el selector, el WebAssembly, los errores por codigo y los formatos.
/// </summary>
public class IdiomaDelAltaTests
{
    // ── Servidor: que idioma tiene la peticion ──────────────────────────────

    [Theory]
    [InlineData("es-MX,es;q=0.9,en;q=0.8", "es-ES")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("fr-CH,fr;q=0.9", "fr-FR")]
    [InlineData("de", "de-DE")]
    [InlineData("zh-TW", "zh-CN")]
    [InlineData("ko", "ko-KR")]
    [InlineData("ka-GE", "ka-GE")]
    [InlineData("it-IT,it;q=0.9", "it-IT")]
    [InlineData("en-GB", "en-US")]
    [InlineData("ru-RU,ru;q=0.9,ko;q=0.5", "ko-KR")]      // el primero que SI soporta, por orden de preferencia
    [InlineData("de;q=0.5,ko;q=0.9", "ko-KR")]            // respeta q, no el orden en que viene
    public void El_idioma_del_navegador_se_acepta_si_es_uno_de_los_nueve(string acceptLanguage, string esperada)
        => IdiomaDeLaPagina.DelNavegador(acceptLanguage)!.Cultures.Single().Value.Should().Be(esperada);

    [Theory]
    [InlineData("")]
    [InlineData("ru-RU,ru;q=0.9")]
    [InlineData("*")]
    [InlineData("es;q=0")]
    public void Si_el_navegador_no_pide_ninguno_de_los_nueve_no_decide_nada(string acceptLanguage)
        => IdiomaDeLaPagina.DelNavegador(acceptLanguage).Should().BeNull();

    /// <summary>Corre los proveedores como lo hace el middleware: el primero que contesta manda.</summary>
    private static async Task<string> CulturaDe(string? cookie, string? acceptLanguage)
    {
        var ctx = new DefaultHttpContext();
        if (cookie is not null) ctx.Request.Headers.Cookie = $".AspNetCore.Culture={Uri.EscapeDataString(cookie)}";
        if (acceptLanguage is not null) ctx.Request.Headers.AcceptLanguage = acceptLanguage;

        var opciones = IdiomaDeLaPagina.Opciones();
        foreach (var proveedor in opciones.RequestCultureProviders)
        {
            var r = await proveedor.DetermineProviderCultureResult(ctx);
            if (r is not null) return r.Cultures.Single().Value;
        }
        return opciones.DefaultRequestCulture.Culture.Name;
    }

    [Fact]
    public async Task La_cookie_de_idioma_manda_sobre_el_navegador()
        => (await CulturaDe("c=ko-KR|uic=ko-KR", "es-ES,es;q=0.9")).Should().Be("ko-KR");

    [Fact]
    public async Task Sin_cookie_manda_el_navegador_si_es_uno_de_los_nueve()
        => (await CulturaDe(null, "de-DE,de;q=0.9")).Should().Be("de-DE");

    [Fact]
    public async Task Sin_cookie_y_con_un_navegador_de_otro_idioma_es_ingles()
        => (await CulturaDe(null, "ru-RU,ru;q=0.9")).Should().Be("en-US");

    [Fact]
    public async Task Sin_nada_es_ingles()
        => (await CulturaDe(null, null)).Should().Be("en-US");

    [Fact]
    public void Las_opciones_soportan_exactamente_las_nueve_culturas()
    {
        var o = IdiomaDeLaPagina.Opciones();
        o.SupportedCultures!.Select(c => c.Name).Should().BeEquivalentTo(LanguageCodeMapper.SupportedCultureNames);
        o.SupportedUICultures!.Select(c => c.Name).Should().BeEquivalentTo(LanguageCodeMapper.SupportedCultureNames);
    }

    // ── El selector de idioma: /culture ─────────────────────────────────────

    private static async Task<HttpContext> Culture(string query)
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();
        app.MapCultureEndpoint();

        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Single();
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Request.Path = IdiomaDeLaPagina.CulturePath;
        ctx.Request.QueryString = new QueryString(query);
        ctx.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(ctx);
        return ctx;
    }

    [Fact]
    public async Task El_selector_escribe_la_cookie_de_idioma_y_vuelve_a_la_pagina()
    {
        var ctx = await Culture("?culture=ko-KR&redirectUri=%2Fambassador-join%2Fnick%3Fx%3D1");

        ctx.Response.Headers.Location.ToString().Should().Be("/ambassador-join/nick?x=1");
        var cookie = ctx.Response.Headers.SetCookie.ToString();
        cookie.Should().Contain(".AspNetCore.Culture=").And.Contain("ko-KR").And.Contain("httponly", Exactly.Once());
    }

    [Theory]
    [InlineData("?culture=ru-RU&redirectUri=%2F")]       // no es una de las nueve
    [InlineData("?culture=%3Cscript%3E&redirectUri=%2F")]
    public async Task El_selector_no_escribe_la_cookie_de_un_idioma_que_no_es_de_los_nueve(string query)
    {
        var ctx = await Culture(query);

        ctx.Response.Headers.SetCookie.ToString().Should().BeEmpty();
        ctx.Response.Headers.Location.ToString().Should().Be("/");
    }

    [Theory]
    [InlineData("%2F%2Fevil.example")]
    [InlineData("%2F%5Cevil.example")]
    public async Task El_selector_nunca_redirige_fuera_del_sitio(string destino)
    {
        var ctx = await Culture($"?culture=es-ES&redirectUri={destino}");

        ctx.Response.Headers.Location.ToString().Should().Be("/");
    }

    // ── appsettings.json del cliente: lleva el idioma ───────────────────────

    private static async Task<JsonElement> ConfigDelCliente(RequestCulture? cultura)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SignupApiBaseUrl"] = "https://localhost:7005"
        }).Build();
        var middleware = new ClientConfigurationMiddleware(_ => Task.CompletedTask, config);

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/appsettings.json";
        ctx.Response.Body = new MemoryStream();
        if (cultura is not null)
            ctx.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(cultura, null));
        await middleware.InvokeAsync(ctx);

        ctx.Response.Headers.Vary.ToString().Should().Contain("Cookie").And.Contain("Accept-Language");
        ctx.Response.Body.Position = 0;
        return JsonDocument.Parse(ctx.Response.Body).RootElement.Clone();
    }

    [Theory]
    [InlineData("ko-KR", "ko-KR")]
    [InlineData("es-ES", "es-ES")]
    [InlineData("ka-GE", "ka-GE")]
    [InlineData("ru-RU", "en-US")]
    public async Task El_cliente_recibe_el_idioma_que_decidio_el_servidor(string decidida, string enviada)
    {
        var json = await ConfigDelCliente(new RequestCulture(decidida));

        json.GetProperty(CulturaDelCliente.ConfigurationKey).GetString().Should().Be(enviada);
        json.GetProperty("SignupApiBaseUrl").GetString().Should().Be("https://localhost:7005");
    }

    [Fact]
    public async Task Sin_localizacion_en_la_peticion_el_cliente_recibe_ingles()
        => (await ConfigDelCliente(null)).GetProperty(CulturaDelCliente.ConfigurationKey).GetString().Should().Be("en-US");

    // ── WebAssembly: aplicar la cultura ─────────────────────────────────────

    [Theory]
    [InlineData("es-ES", "es-ES")]
    [InlineData("ko-KR", "ko-KR")]
    [InlineData("ko", "ko-KR")]
    [InlineData("xx-YY", "en-US")]
    [InlineData(null, "en-US")]
    public void El_cliente_aplica_la_cultura_o_cae_al_ingles(string? recibida, string esperada)
    {
        var antes = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture,
                     CultureInfo.DefaultThreadCurrentCulture, CultureInfo.DefaultThreadCurrentUICulture);
        try
        {
            CulturaDelCliente.Aplicar(recibida).Name.Should().Be(esperada);
            CultureInfo.CurrentCulture.Name.Should().Be(esperada);
            CultureInfo.CurrentUICulture.Name.Should().Be(esperada);
            CultureInfo.DefaultThreadCurrentUICulture!.Name.Should().Be(esperada);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture,
             CultureInfo.DefaultThreadCurrentCulture, CultureInfo.DefaultThreadCurrentUICulture) = antes;
        }
    }

    // ── Errores de la API por codigo ────────────────────────────────────────

    private static IStringLocalizer<LiteResources> Localizador()
    {
        var sp = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        return sp.GetRequiredService<IStringLocalizer<LiteResources>>();
    }

    private static T Con<T>(string cultura, Func<T> f)
    {
        var antes = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultura); return f(); }
        finally { CultureInfo.CurrentUICulture = antes; }
    }

    [Theory]
    [InlineData("es-ES")]
    [InlineData("pt-BR")]
    [InlineData("fr-FR")]
    [InlineData("de-DE")]
    [InlineData("zh-CN")]
    [InlineData("it-IT")]
    [InlineData("ko-KR")]
    [InlineData("ka-GE")]
    [InlineData("en-US")]
    public void Un_codigo_de_error_conocido_se_traduce_y_no_deja_pasar_el_texto_del_servidor(string cultura)
    {
        var textos = RecursosDelAltaTests.Leer(cultura[..2]);
        foreach (var codigo in RecursosDelAltaTests.CodigosDeError)
        {
            var enseñado = Con(cultura, () => SignupMessages.FromApi(Localizador(), codigo, "texto del servidor en ingles"));
            enseñado.Should().Be(textos["Signup.Error." + codigo], $"{cultura}/{codigo}");
        }
    }

    [Fact]
    public void Un_codigo_sin_traduccion_deja_pasar_el_texto_del_servidor_y_sin_nada_el_generico()
    {
        var l = Localizador();
        SignupMessages.FromApi(l, "CODIGO_NUEVO", "El texto del servidor").Should().Be("El texto del servidor");
        SignupMessages.FromApi(l, "CODIGO_NUEVO", null, ["Primer error"]).Should().Be("Primer error");
        SignupMessages.FromApi(l, null, null).Should().Be(RecursosDelAltaTests.Leer("en")["Signup.Error.Generic"]);
        SignupMessages.FromApi(l, null, null, null, "Signup.Error.CouldNotComplete")
            .Should().Be(RecursosDelAltaTests.Leer("en")["Signup.Error.CouldNotComplete"]);
    }

    [Fact]
    public void Un_error_de_validacion_lleva_el_aviso_traducido_y_el_detalle_del_servidor()
    {
        var texto = Con("es-ES", () => SignupMessages.FromApi(Localizador(), "VALIDATION_ERROR", "'Email' no es valido"));

        texto.Should().Be(RecursosDelAltaTests.Leer("es")["Signup.Error.ValidationPrefix"] + " 'Email' no es valido");
    }

    [Fact]
    public void Los_mensajes_del_token_se_reconocen_y_se_traducen()
    {
        var es = RecursosDelAltaTests.Leer("es");
        Con("es-ES", () => SignupMessages.Token(Localizador(), true, "Token is valid.")).Should().Be(es["Signup.Token.Valid"]);
        Con("es-ES", () => SignupMessages.Token(Localizador(), false, "This token is not valid for this signup."))
            .Should().Be(es["Signup.Token.NotValid"]);
        Con("es-ES", () => SignupMessages.Token(Localizador(), false, "This token only covers: VIP, Elite. Please adjust your product selection."))
            .Should().Be(string.Format(es["Signup.Token.OnlyCovers"], "VIP, Elite"));
        // Cualquier otra cosa que diga el servidor: el aviso generico, nunca ingles suelto.
        Con("es-ES", () => SignupMessages.Token(Localizador(), false, "algo raro")).Should().Be(es["Signup.Token.NotValid"]);
    }

    [Fact]
    public void Los_avisos_de_la_tarjeta_salen_en_el_idioma_de_la_persona()
    {
        var ko = RecursosDelAltaTests.Leer("ko");
        Con("ko-KR", () => CardPayment.Validate("123", 1, 2030, "123", p => SignupMessages.CardProblem(Localizador(), p)))
            .Should().Be(ko["Signup.Card.Error.Number"]);
        Con("ko-KR", () => CardPayment.Validate("4111111111111111", 0, 2030, "123", p => SignupMessages.CardProblem(Localizador(), p)))
            .Should().Be(ko["Signup.Card.Error.Month"]);
        Con("ko-KR", () => CardPayment.Validate("4111111111111111", 1, 0, "123", p => SignupMessages.CardProblem(Localizador(), p)))
            .Should().Be(ko["Signup.Card.Error.Year"]);
        Con("ko-KR", () => CardPayment.Validate("4111111111111111", 1, 2030, "1", p => SignupMessages.CardProblem(Localizador(), p)))
            .Should().Be(ko["Signup.Card.Error.Cvv"]);
        CardPayment.Validate("4111111111111111", 1, 2030, "123", p => "x").Should().BeNull();
        // La sobrecarga de siempre sigue dando el aviso en ingles.
        CardPayment.Validate("123", 1, 2030, "123").Should().Contain("card number");
    }

    [Fact]
    public async Task Un_429_del_limitador_es_un_fallo_traducible_y_no_un_error_de_lectura()
    {
        var http = new HttpClient(new Respuesta(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)))
        { BaseAddress = new Uri("https://signup.pruebas/") };

        var r = await EntraxSignupApi.StartAsync(http, "ORD-1");

        r.Outcome.Should().Be(EntraxStartOutcome.Failed);
        r.ErrorCode.Should().Be(SignupMessages.TooManyRequestsCode);
    }

    [Fact]
    public async Task Un_fallo_sin_cuerpo_util_lleva_el_codigo_propio_del_cliente()
    {
        var http = new HttpClient(new Respuesta(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        { Content = new StringContent("<html>502</html>", Encoding.UTF8, "text/html") }))
        { BaseAddress = new Uri("https://signup.pruebas/") };

        var r = await EntraxSignupApi.StartAsync(http, "ORD-1");

        r.ErrorCode.Should().Be(SignupMessages.SbpGenericCode);
    }

    private sealed class Respuesta(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f(r));
    }

    [Theory]
    [InlineData("ENTRAX_QR_ALREADY_ACTIVE")]
    [InlineData("ENTRAX_PAYMENT_CONFIRMING")]
    [InlineData("ENTRAX_IN_PROGRESS")]
    public async Task Los_fallos_de_Entrax_que_la_pantalla_distingue_llevan_su_codigo(string codigo)
    {
        var http = new HttpClient(new Respuesta(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        { Content = new StringContent($$"""{"success":false,"errorCode":"{{codigo}}","errors":["x"]}""", Encoding.UTF8, "application/json") }))
        { BaseAddress = new Uri("https://signup.pruebas/") };

        var r = await EntraxSignupApi.StartAsync(http, "ORD-1", attempts: 1);

        r.ErrorCode.Should().Be(codigo);
    }

    // ── Formatos segun la cultura ───────────────────────────────────────────

    [Theory]
    [InlineData("en-US", 1234.5, "$1,234.50")]
    [InlineData("ko-KR", 1234.5, "$1,234.50")]
    [InlineData("zh-CN", 1234.5, "$1,234.50")]
    [InlineData("es-ES", 1234.5, "1.234,50 $")]
    [InlineData("de-DE", 1234.5, "1.234,50 $")]
    [InlineData("fr-FR", 1234.5, "1 234,50 $")]
    [InlineData("pt-BR", 1234.5, "$ 1.234,50")]
    [InlineData("it-IT", 1234.5, "1.234,50 $")]
    [InlineData("en-US", -5, "-$5.00")]
    public void El_monto_va_en_dolares_con_el_formato_de_la_cultura(string cultura, double valor, string esperado)
        => NumeroCorto.MontoEnCultura((decimal)valor, CultureInfo.GetCultureInfo(cultura)).Should().Be(esperado);

    [Fact]
    public void El_monto_de_siempre_sigue_siendo_el_mismo_para_los_portales()
        => NumeroCorto.Monto(1234.5m).Should().Be("$1,234.50");

    // ── Textos con partes (enlaces, negritas) ───────────────────────────────

    [Fact]
    public void Las_plantillas_ponen_cada_fragmento_donde_la_traduccion_lo_pide_aunque_cambie_el_orden()
    {
        using var ctx = new BunitContext();

        var cut = ctx.Render<Microsoft.AspNetCore.Components.CascadingValue<int>>(p => p
            .Add(c => c.Value, 1)
            .AddChildContent(LiteText.Slots("antes {1} medio {0} despues {0}", LiteText.Strong("A"), LiteText.Link("B"))));

        cut.Markup.Should().Contain("antes <a href=\"#\" target=\"_blank\" rel=\"noopener\">B</a> medio <strong>A</strong> despues <strong>A</strong>");
    }

    [Fact]
    public void Un_nombre_con_signos_de_marcado_no_inyecta_html()
    {
        using var ctx = new BunitContext();

        var cut = ctx.Render<Microsoft.AspNetCore.Components.CascadingValue<int>>(p => p
            .Add(c => c.Value, 1)
            .AddChildContent(LiteText.Slots("Hola {0}", LiteText.Strong("<img src=x onerror=alert(1)>"))));

        cut.Markup.Should().Contain("&lt;img src=x onerror=alert(1)&gt;").And.NotContain("<img");
    }

    // ── El selector de idioma, el mismo de los portales ─────────────────────

    [Theory]
    [InlineData("ko-KR", "kr")]
    [InlineData("es-ES", "es")]
    [InlineData("ka-GE", "ge")]
    [InlineData("en-US", "en")]
    [InlineData("pt-BR", "pt")]
    public void El_selector_ofrece_los_nueve_idiomas_y_marca_el_actual(string cultura, string codigoActivo)
    {
        var antes = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultura);
            using var ctx = new BunitContext();
            ctx.Services.AddLocalization();

            var cut = ctx.Render<LanguageSwitcher>();

            var enlaces = cut.FindAll("a.dropdown-item");
            enlaces.Should().HaveCount(9);
            enlaces.Select(a => a.GetAttribute("href")!).Should().OnlyContain(h => h.StartsWith("/culture?culture="));
            enlaces.Select(a => Uri.UnescapeDataString(a.GetAttribute("href")!.Split("culture=")[1].Split('&')[0]))
                .Should().BeEquivalentTo(LanguageCodeMapper.SupportedCultureNames);
            cut.Find("a.dropdown-item.active").GetAttribute("href")!.Should().Contain(Uri.EscapeDataString(LanguageCodeMapper.ToCultureName(codigoActivo)));
            cut.Find("button").GetAttribute("title").Should().Be(RecursosDelAltaTests.Leer(cultura[..2])["Language.Change"]);

            // Carga completa en cada cambio: con la navegacion mejorada de Blazor el idioma solo cambiaba una vez.
            enlaces.Should().OnlyContain(a => a.GetAttribute("data-enhance-nav") == "false");
            // Bandera SVG en cada idioma y en el boton (Windows no dibuja los emojis de bandera), con punto
            // decimal aunque la cultura use coma.
            enlaces.Should().OnlyContain(a => a.QuerySelector("svg.lang-flag") != null);
            cut.Find("button svg.lang-flag").Should().NotBeNull();
            cut.Markup.Should().NotContain("🇺🇸");
            cut.FindAll("svg.lang-flag *").SelectMany(e => e.Attributes)
                .Where(at => at.Name is "x" or "y" or "width" or "height" or "cx" or "cy" or "r")
                .Should().OnlyContain(at => !at.Value.Contains(','));
            cut.Markup.Should().Contain("rotate(-56.3)").And.Contain("5.25");
        }
        finally { CultureInfo.CurrentUICulture = antes; }
    }
}
