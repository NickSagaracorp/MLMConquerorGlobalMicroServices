using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.Signups.Client.Pages;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Localizacion;

/// <summary>
/// Las pantallas del alta (Signup.razor, MemberJoin.razor y el flujo del QR) no llevan texto escrito a mano:
/// todo sale de los recursos en el idioma de la persona. Dos comprobaciones: una sobre el CODIGO (ningun
/// texto visible en ingles dentro del marcado) y otra sobre el RESULTADO (las pantallas pintadas en cada uno
/// de los nueve idiomas dicen lo que dice su archivo de recursos y no dejan ver ninguna clave).
/// </summary>
public class PaginasDelAltaLocalizadasTests
{
    // ── Nada escrito a mano ─────────────────────────────────────────────────

    private static string Cliente(params string[] ruta) =>
        Path.Combine([RecursosDelAltaTests.Root(), "MLMConquerorGlobalEdition.Signups.Client", .. ruta]);

    /// <summary>
    /// Texto visible que quedo escrito a mano en un .razor: los nodos de texto del marcado y los atributos
    /// placeholder / title / alt / aria-label, sin comentarios, sin el codigo y sin lo que es un dato y no un
    /// texto (la marca, las direcciones postales, los formatos de ejemplo).
    /// </summary>
    public static List<string> TextoEscritoAMano(string razor)
    {
        var s = razor.Replace("\r\n", "\n");
        var codigo = s.IndexOf("\n@code", StringComparison.Ordinal);
        if (codigo > 0) s = s[..codigo];

        s = Regex.Replace(s, @"@\*[\s\S]*?\*@", "");
        s = Regex.Replace(s, @"<!--[\s\S]*?-->", "");
        s = Regex.Replace(s, @"<address>[\s\S]*?</address>", "");
        // Lo que no es texto de la pantalla, en este orden: los correos (un dato; el @ los confundiria con
        // Razor), el control de flujo (@if, @foreach...), las expresiones (@(..), @L[..]; dentro llevan
        // >, < y palabras que no son texto) y las declaraciones dentro de un @for o un @{ }.
        s = Regex.Replace(s, @"[\w.+-]+@[\w-]+(\.[\w-]+)+", "");
        s = QuitarControlDeFlujo(s);
        s = QuitarExpresionesRazor(s);
        s = Regex.Replace(s, @"\bvar\s+\w+\s*=[^;]*;", "");

        var hallazgos = new List<string>();

        foreach (System.Text.RegularExpressions.Match m in Regex.Matches(s, @">([^<>]+)(?=<)"))
        {
            var t = m.Groups[1].Value;
            t = QuitarExpresionesRazor(t);
            t = Regex.Replace(t, @"[{}]", " ");
            t = Regex.Replace(t, @"MLM Conqueror|WhatsApp|mlmconqueror\.com/|©|…", "").Trim();
            if (Regex.IsMatch(t, "[A-Za-z]{3,}")) hallazgos.Add("texto: " + Regex.Replace(t, @"\s+", " "));
        }

        foreach (System.Text.RegularExpressions.Match m in Regex.Matches(s, "\\b(placeholder|title|alt|aria-label)=\"([^\"@][^\"]*)\""))
        {
            var v = m.Groups[2].Value;
            // Formatos de ejemplo y nombres de redes sociales: no son texto traducible.
            if (Regex.IsMatch(v, @"^(9X+|name@example\.com|TOKEN-XXXX|Facebook|Instagram|YouTube|Twitter/X|LinkedIn)$")) continue;
            if (Regex.IsMatch(v, "[A-Za-z]{3,}")) hallazgos.Add($"{m.Groups[1].Value}: {v}");
        }

        return hallazgos;
    }

    /// <summary>Quita <c>@if (...)</c>, <c>@foreach (...)</c>, <c>else</c>, <c>@{ ... }</c>: son codigo, no texto.</summary>
    private static string QuitarControlDeFlujo(string s)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            var resto = s.AsSpan(i);
            if (resto.StartsWith("@if") || resto.StartsWith("@foreach") || resto.StartsWith("@for ")
                || resto.StartsWith("@for(") || resto.StartsWith("@switch") || resto.StartsWith("@while"))
            {
                var abre = s.IndexOf('(', i);
                i = abre < 0 ? s.Length : SaltarBalanceado(s, abre, '(', ')');
                continue;
            }
            if (resto.StartsWith("else if"))
            {
                var abre = s.IndexOf('(', i);
                i = abre < 0 ? s.Length : SaltarBalanceado(s, abre, '(', ')');
                continue;
            }
            if (resto.StartsWith("else") && (i + 4 >= s.Length || !char.IsLetterOrDigit(s[i + 4])))
            {
                i += 4;
                continue;
            }
            if (resto.StartsWith("@{"))
            {
                i = SaltarBalanceado(s, i + 1, '{', '}');
                continue;
            }
            sb.Append(s[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Quita las expresiones de Razor de un texto: <c>@(...)</c>, <c>@L["..."]</c>, <c>@Algo.Otro(...)</c>.</summary>
    private static string QuitarExpresionesRazor(string t)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < t.Length)
        {
            if (t[i] == '@' && i + 1 < t.Length)
            {
                if (t[i + 1] == '(') { i = SaltarBalanceado(t, i + 1, '(', ')'); continue; }
                if (char.IsLetter(t[i + 1]) || t[i + 1] == '_')
                {
                    var j = i + 1;
                    while (j < t.Length)
                    {
                        if (char.IsLetterOrDigit(t[j]) || t[j] == '_' || t[j] == '.') { j++; continue; }
                        if (t[j] == '[') { j = SaltarBalanceado(t, j, '[', ']'); continue; }
                        if (t[j] == '(') { j = SaltarBalanceado(t, j, '(', ')'); continue; }
                        break;
                    }
                    i = j;
                    continue;
                }
            }
            sb.Append(t[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Indice justo despues del cierre que equilibra la apertura en <paramref name="abre"/>.</summary>
    private static int SaltarBalanceado(string s, int abre, char a, char c)
    {
        var nivel = 0;
        var enCadena = false;
        for (var i = abre; i < s.Length; i++)
        {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) enCadena = !enCadena;
            if (enCadena) continue;
            if (s[i] == a) nivel++;
            else if (s[i] == c && --nivel == 0) return i + 1;
        }
        return s.Length;
    }

    [Theory]
    [InlineData("Pages", "Signup.razor")]
    [InlineData("Pages", "MemberJoin.razor")]
    [InlineData("Payments", "EntraxSignupFlow.razor")]
    public void Las_pantallas_del_alta_no_llevan_texto_visible_escrito_a_mano(string carpeta, string archivo)
    {
        var hallazgos = TextoEscritoAMano(File.ReadAllText(Cliente(carpeta, archivo)));

        hallazgos.Should().BeEmpty(
            "todo texto visible del alta sale de LiteResources (IStringLocalizer) para poder verse en los nueve idiomas");
    }

    [Fact]
    public void El_detector_de_texto_escrito_a_mano_encuentra_el_ingles_y_deja_pasar_lo_localizado()
    {
        TextoEscritoAMano("""<h5>Select your membership</h5><span>@L["Signup.X"]</span>""")
            .Should().ContainSingle().Which.Should().Contain("Select your membership");

        TextoEscritoAMano("""<input placeholder="Enter code" /><input placeholder="@L["Signup.Y"]" />""")
            .Should().ContainSingle().Which.Should().Contain("Enter code");

        TextoEscritoAMano("""
            @if (_x)
            {
                <p>@L["Signup.A"]</p>
            }
            else
            {
                <p class="a">@(_x ? "a" : "b")</p>
            }
            """).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Pages", "Signup.razor")]
    [InlineData("Pages", "MemberJoin.razor")]
    public void Las_pantallas_no_escriben_mensajes_de_error_en_ingles_en_el_codigo(string carpeta, string archivo)
    {
        var codigo = File.ReadAllText(Cliente(carpeta, archivo));
        codigo = codigo[codigo.IndexOf("@code", StringComparison.Ordinal)..];

        // Lo que se le asigna a las variables que pinta la pantalla sale de L[...] / SignupMessages, no de un literal.
        Regex.Matches(codigo, @"(_error|_couponMsg|_slugStatusMsg|_tokenMessage)\s*=\s*(\$?""[^""]*[A-Za-z]{3,}[^""]*"")")
            .Select(m => m.Value).Should().BeEmpty();
    }

    // ── Las pantallas pintadas en los nueve idiomas ─────────────────────────

    private sealed class ApiDelAlta : IHttpClientFactory
    {
        /// <summary>Las direcciones pedidas (ruta y consulta), para comprobar que se pide en el idioma de la pagina.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Pedidas { get; } = new();

        private sealed class Manejador(System.Collections.Concurrent.ConcurrentQueue<string> pedidas) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                pedidas.Enqueue(req.RequestUri!.PathAndQuery);
                var ruta = req.RequestUri!.AbsolutePath;
                string json = ruta switch
                {
                    "/api/v1/signups/countries" => """
                        {"success":true,"data":[{"iso2":"US","iso3":"USA","nameEn":"United States","nameNative":"United States","defaultLanguageCode":"en","flagEmoji":"🇺🇸","phoneCode":"+1","isActive":true,"hasStates":true},
                                                {"iso2":"RU","iso3":"RUS","nameEn":"Russia","nameNative":"Россия","defaultLanguageCode":"ru","flagEmoji":"🇷🇺","phoneCode":"+7","isActive":true,"hasStates":false}]}
                        """,
                    "/api/v1/signups/payment-options" => """{"success":true,"data":{"entraxCountries":["US"],"cardEnabled":true}}""",
                    "/api/v1/signups/crypto-deposit-addresses" => """{"success":true,"data":[{"currency":"USDT","address":"TXYZ","network":"TRC20"}]}""",
                    "/api/v1/signups/products" => """
                        {"success":true,"data":[
                          {"id":"CORP","name":"Corporate Fee","price":25,"corporateFee":true,"joinPageMembership":false,"setupFee":0,"monthlyFee":0},
                          {"id":"VIP","name":"VIP","price":80,"corporateFee":false,"joinPageMembership":true,"membershipLevelId":2,"setupFee":50,"monthlyFee":30}]}
                        """,
                    _ => """{"success":false}"""
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }
        }

        public HttpClient CreateClient(string name) => new(new Manejador(Pedidas)) { BaseAddress = new Uri("https://signup.pruebas/") };
    }

    private static BunitContext NuevoContexto(ApiDelAlta? api = null)
    {
        var ctx = new BunitContext();
        ctx.Services.AddSingleton<IHttpClientFactory>(api ?? new ApiDelAlta());
        ctx.Services.AddLocalization();
        ctx.Services.AddScoped<ICardTokenizationService, SimulatedCardTokenizationService>();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        return ctx;
    }

    private static readonly Regex ClaveSinResolver = new(@"\b(Signup|Language)\.[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+", RegexOptions.Compiled);

    private static void ConCultura(string cultura, Action accion)
    {
        var antes = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultura);
            accion();
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = antes;
        }
    }

    // ── Cambiar de idioma no pierde el pais ni deja el modal encima del selector ──

    [Theory]
    [InlineData("Signup")]
    [InlineData("MemberJoin")]
    public Task El_pais_elegido_se_guarda_en_la_pestana(string pagina)
        => pagina == "Signup" ? GuardaElPais<Signup>() : GuardaElPais<MemberJoin>();

    private static async Task GuardaElPais<TPagina>() where TPagina : IComponent
    {
        using var ctx = NuevoContexto();
        var cut = ctx.Render<TPagina>();
        await cut.WaitForStateAsync(() => cut.FindAll(".modal-body button").Count > 0);

        await cut.InvokeAsync(() => cut.Find(".modal-body button").Click());

        cut.WaitForAssertion(() => ctx.JSInterop.VerifyInvoke("sessionStorage.setItem")
            .Arguments.Should().Equal("signup.pais", "US"));
    }

    [Theory]
    [InlineData("Signup")]
    [InlineData("MemberJoin")]
    public Task Tras_recargar_por_el_idioma_el_pais_se_restaura_y_el_modal_no_vuelve(string pagina)
        => pagina == "Signup" ? RestauraElPais<Signup>() : RestauraElPais<MemberJoin>();

    private static async Task RestauraElPais<TPagina>() where TPagina : IComponent
    {
        using var ctx = NuevoContexto();
        ctx.JSInterop.Setup<string?>("sessionStorage.getItem", "signup.pais").SetResult("RU");

        var cut = ctx.Render<TPagina>();

        await cut.WaitForStateAsync(() => cut.Markup.Contains("pricing-sidebar"));
        cut.FindAll(".modal-body .country-item, .modal-body button.btn").Should().BeEmpty("el modal de pais no vuelve a abrirse");
        cut.Markup.Should().Contain("Russia");
    }

    // ── Los productos se piden en el idioma de la pagina (su descripcion sale traducida) ──

    [Theory]
    [InlineData("Signup", "es-ES")]
    [InlineData("MemberJoin", "ko-KR")]
    public Task Los_productos_se_piden_en_el_idioma_de_la_pagina(string pagina, string cultura)
        => ConCulturaAsync(cultura, () => pagina == "Signup" ? PideEnSuIdioma<Signup>(cultura) : PideEnSuIdioma<MemberJoin>(cultura));

    private static async Task PideEnSuIdioma<TPagina>(string cultura) where TPagina : IComponent
    {
        var api = new ApiDelAlta();
        using var ctx = NuevoContexto(api);
        var cut = ctx.Render<TPagina>();
        await cut.WaitForStateAsync(() => cut.FindAll(".modal-body button").Count > 0);

        await cut.InvokeAsync(() => cut.Find(".modal-body button").Click());
        await cut.WaitForStateAsync(() => cut.Markup.Contains("pricing-sidebar"));

        api.Pedidas.Where(u => u.StartsWith("/api/v1/signups/products")).Should().NotBeEmpty()
            .And.OnlyContain(u => u.Contains("lang=" + cultura));
    }

    public static IEnumerable<object[]> PaginasPorIdioma =>
        from idioma in RecursosDelAltaTests.Idiomas
        from pagina in new[] { "Signup", "MemberJoin" }
        select new object[] { idioma, pagina };

    /// <summary>La cultura completa de cada archivo de recursos (la que decide el servidor).</summary>
    private static string Cultura(string idioma) => MLMConquerorGlobalEdition.SharedKernel.LanguageCodeMapper.SupportedCultureNames
        .Single(c => c.StartsWith(idioma + "-", StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(PaginasPorIdioma))]
    public async Task La_pagina_sale_en_el_idioma_de_la_persona_en_todos_sus_pasos(string idioma, string pagina)
    {
        var textos = RecursosDelAltaTests.Leer(idioma);

        await ConCulturaAsync(Cultura(idioma), async () =>
        {
            if (pagina == "Signup") await Recorrer<Signup>(idioma, pagina, textos);
            else await Recorrer<MemberJoin>(idioma, pagina, textos);
        });
    }

    private static async Task Recorrer<TPagina>(string idioma, string pagina, Dictionary<string, string> textos)
        where TPagina : IComponent
    {
        {
            using var ctx = NuevoContexto();
            var cut = ctx.Render<TPagina>();
            await cut.WaitForStateAsync(() => cut.FindAll(".modal-body button").Count > 0);

            // 1. Al abrir: cabecera y ventana del pais.
            Dicen(cut, textos, "Signup.SecureEnrollment", "Signup.CountryModal.Title", "Signup.CountryModal.Subtitle",
                "Signup.Footer.FollowUs", "Signup.Footer.Support");
            cut.Markup.Should().Contain("language-switcher", "el selector de idioma esta en la cabecera");
            cut.FindAll(".language-switcher .dropdown-item").Should().HaveCount(9);

            // 2. Con pais elegido salen los formularios.
            await cut.InvokeAsync(() => cut.Find(".modal-body button").Click());
            await cut.WaitForStateAsync(() => cut.Markup.Contains("pricing-sidebar"));
            cut.WaitForAssertion(() => cut.Markup.Should().Contain(Encode(textos["Signup.Summary.Title"])));

            Dicen(cut, textos, "Signup.Membership.Title", "Signup.Contact.Title", "Signup.Payment.Title",
                "Signup.Summary.Title", "Signup.Summary.DueToday", "Signup.Summary.CancelAnytime",
                "Signup.Membership.ContinueWithout", "Signup.Captcha.Placeholder", "Signup.Join.SecureCheckout");

            // 3. Cada pestana de pago.
            foreach (var pestana in cut.FindAll(".pay-tabs .nav-link").Select((_, i) => i).ToList())
            {
                await cut.InvokeAsync(() => cut.FindAll(".pay-tabs .nav-link")[pestana].Click());
                SinClavesSinResolver(cut, idioma, pagina);
            }
            Dicen(cut, textos, "Signup.Tab.CreditCard", "Signup.Tab.Token", "Signup.Tab.Crypto", "Signup.Tab.Sbp");

            // 4. El resumen en la moneda de la cultura (el simbolo es siempre el dolar).
            cut.Find(".pricing-sidebar__total .total-amount").TextContent.Should().Contain("$");

            // 5. Ventana de "sin membresia" y facturacion distinta.
            await cut.InvokeAsync(() => cut.Find("button.btn-link").Click());
            Dicen(cut, textos, "Signup.NoMembership.Title", "Signup.NoMembership.AddLater", "Signup.NoMembership.GoBack");

            SinClavesSinResolver(cut, idioma, pagina);
        }
    }

    private static void Dicen<T>(IRenderedComponent<T> cut, Dictionary<string, string> textos, params string[] claves)
        where T : IComponent
    {
        var markup = cut.Markup;
        foreach (var clave in claves)
            markup.Should().Contain(Encode(textos[clave]), $"la pantalla debe decir «{textos[clave]}» ({clave})");
    }

    // El marcado de bUnit codifica como el navegador en un nodo de texto: solo &, < y >.
    private static string Encode(string texto) => texto.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static void SinClavesSinResolver<T>(IRenderedComponent<T> cut, string idioma, string pagina)
        where T : IComponent
        => ClaveSinResolver.Matches(cut.Markup).Select(m => m.Value).Distinct()
            .Should().BeEmpty($"{pagina}/{idioma}: hay claves de recursos que no se resolvieron (se ve la clave en vez del texto)");

    private static async Task ConCulturaAsync(string cultura, Func<Task> accion)
    {
        var antes = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultura);
            await accion();
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = antes;
        }
    }

    [Fact]
    public void Con_una_cultura_que_no_es_una_de_las_nueve_el_alta_sale_en_ingles()
    {
        var ingles = RecursosDelAltaTests.Leer("en");
        ConCultura("ru-RU", () =>
        {
            using var ctx = NuevoContexto();
            var cut = ctx.Render<Signup>();
            cut.Markup.Should().Contain(Encode(ingles["Signup.SecureEnrollment"]));
        });
    }
}
