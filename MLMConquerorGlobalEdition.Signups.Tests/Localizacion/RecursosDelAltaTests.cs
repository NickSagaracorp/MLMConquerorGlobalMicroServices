using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Localizacion;

/// <summary>
/// Los textos del alta publica (Signups.Client) viven en <c>SharedComponents.Lite/Resources/LiteResources*.resx</c>,
/// uno por cada uno de los nueve idiomas de la aplicacion. Estas pruebas son la paridad: una clave que falte
/// en un idioma, un marcador <c>{0}</c> que no coincida o un texto que se quedo en ingles se ven aqui y no en
/// la pantalla de alguien.
/// </summary>
public class RecursosDelAltaTests
{
    /// <summary>Codigo de archivo de cada idioma (en = el neutro, sin sufijo).</summary>
    public static readonly string[] Idiomas = ["en", "es", "pt", "fr", "de", "zh", "it", "ko", "ka"];

    /// <summary>Los que no son ingles.</summary>
    public static IEnumerable<object[]> OtrosIdiomas => Idiomas.Where(i => i != "en").Select(i => new object[] { i });

    public static IEnumerable<object[]> TodosLosIdiomas => Idiomas.Select(i => new object[] { i });

    /// <summary>
    /// Claves cuyo texto es el mismo en varios idiomas por ser asi en el idioma de la persona (un nombre propio,
    /// una sigla, el nombre de un idioma en su propio idioma, una palabra que coincide). Cualquier otra clave
    /// igual al ingles en un idioma que no es ingles es un texto que se quedo sin traducir.
    /// </summary>
    private static readonly HashSet<string> IgualAlInglesPorNaturaleza = new(StringComparer.Ordinal)
    {
        "Signup.Common.No", "Signup.Website.Placeholder", "Signup.Field.Password", "Signup.Tab.Token",
        "Signup.Tab.Crypto", "Signup.Card.Cvv", "Signup.Footer.HongKong", "Signup.Footer.Dubai",
        "Signup.Footer.France", "Signup.Footer.Support",
        "Lang.en", "Lang.es", "Lang.pt", "Lang.fr", "Lang.it", "Lang.de", "Lang.zh", "Lang.kr", "Lang.ge"
    };

    /// <summary>Codigos de error de SignupAPI que la pantalla del alta traduce por codigo.</summary>
    public static readonly string[] CodigosDeError =
    [
        "SIGNUP_BLOCKED", "EMAIL_TAKEN", "UNDERAGE", "DUPLICATE_REPLICATE_SITE", "SLUG_TAKEN",
        "SIGNUP_EMAIL_BUSY", "SIGNUP_SPONSOR_BUSY", "SIGNUP_SPONSOR_NOT_READY",
        "CORPORATE_SPONSOR_NOT_CONFIGURED", "SPONSOR_NOT_FOUND",
        "CARD_GATEWAY_NOT_CHARGING", "CARD_PAYMENTS_DISABLED", "CARD_DECLINED", "DISCOUNT_CODES_DISABLED",
        "PAYMENT_METHOD_NOT_SUPPORTED", "TOKEN_BUSY", "TOKEN_NOT_VALID", "TOKEN_PRODUCT_MISMATCH",
        "SIGNUP_NOT_FOUND", "NO_PRODUCTS_SELECTED", "NO_VALID_PRODUCTS", "PRODUCT_NOT_ALLOWED_IN_COUNTRY",
        "MEMBERSHIP_LEVEL_NOT_FOUND", "ORDER_ALREADY_SETTLED", "IDENTITY_CREATE_FAILED",
        "ENTRAX_NOT_AVAILABLE", "ENTRAX_UNAVAILABLE", "ENTRAX_IN_PROGRESS", "ENTRAX_QR_ALREADY_ACTIVE",
        "ENTRAX_PAYMENT_CONFIRMING", "ENTRAX_NOTHING_TO_PAY", "ENTRAX_PAYMENT_NOT_FOUND",
        "TOO_MANY_REQUESTS", "SBP_GENERIC"
    ];

    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    public static string CarpetaDeRecursos() =>
        Path.Combine(Root(), "MLMConquerorGlobalEdition.SharedComponents.Lite", "Resources");

    public static string Archivo(string idioma) =>
        Path.Combine(CarpetaDeRecursos(), idioma == "en" ? "LiteResources.resx" : $"LiteResources.{idioma}.resx");

    /// <summary>Clave -> texto de un archivo de recursos.</summary>
    public static Dictionary<string, string> Leer(string idioma)
    {
        var doc = XDocument.Load(Archivo(idioma));
        return doc.Root!.Elements("data").ToDictionary(
            d => (string)d.Attribute("name")!,
            d => (string?)d.Element("value") ?? string.Empty,
            StringComparer.Ordinal);
    }

    private static readonly Regex Marcador = new(@"\{(\d+)\}", RegexOptions.Compiled);

    private static string Marcadores(string texto) =>
        string.Join(",", Marcador.Matches(texto).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x, StringComparer.Ordinal));

    // ── Paridad ─────────────────────────────────────────────────────────────

    [Fact]
    public void Existen_los_nueve_archivos_de_recursos_y_son_los_nueve_idiomas_de_la_aplicacion()
    {
        foreach (var idioma in Idiomas) File.Exists(Archivo(idioma)).Should().BeTrue($"falta LiteResources para {idioma}");

        // Los nueve de LanguageCodeMapper: en, es, pt, fr, de, zh, it, ko (kr), ka (ge).
        var culturas = MLMConquerorGlobalEdition.SharedKernel.LanguageCodeMapper.SupportedCultureNames
            .Select(c => c[..2]).OrderBy(x => x).ToArray();
        culturas.Should().Equal(Idiomas.OrderBy(x => x));
    }

    [Theory]
    [MemberData(nameof(OtrosIdiomas))]
    public void Todos_los_idiomas_tienen_exactamente_las_mismas_claves_que_el_ingles(string idioma)
    {
        var ingles = Leer("en").Keys;
        var otro   = Leer(idioma).Keys;

        ingles.Except(otro).Should().BeEmpty($"{idioma} no tiene estas claves");
        otro.Except(ingles).Should().BeEmpty($"{idioma} tiene claves que el ingles no tiene");
    }

    [Fact]
    public void Hay_claves_Signup_y_ninguna_esta_vacia_en_ningun_idioma()
    {
        Leer("en").Keys.Count(k => k.StartsWith("Signup.", StringComparison.Ordinal))
            .Should().BeGreaterThan(200, "el alta tiene unos cientos de textos");

        foreach (var idioma in Idiomas)
            Leer(idioma).Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key)
                .Should().BeEmpty($"{idioma} tiene textos vacios");
    }

    [Theory]
    [MemberData(nameof(OtrosIdiomas))]
    public void Los_marcadores_de_formato_coinciden_con_los_del_ingles(string idioma)
    {
        var ingles = Leer("en");
        var otro   = Leer(idioma);

        foreach (var (clave, textoEn) in ingles)
            Marcadores(otro[clave]).Should().Be(Marcadores(textoEn), $"{idioma}/{clave}: los marcadores {{n}} deben ser los mismos");
    }

    [Theory]
    [MemberData(nameof(OtrosIdiomas))]
    public void Ningun_texto_del_alta_se_quedo_en_ingles_en_los_otros_idiomas(string idioma)
    {
        var ingles = Leer("en");
        var otro   = Leer(idioma);

        var sinTraducir = ingles
            .Where(kv => otro[kv.Key] == kv.Value && !IgualAlInglesPorNaturaleza.Contains(kv.Key))
            .Select(kv => kv.Key)
            .ToList();

        sinTraducir.Should().BeEmpty($"{idioma}: estas claves siguen en ingles");
    }

    [Theory]
    [MemberData(nameof(TodosLosIdiomas))]
    public void Los_textos_de_las_claves_Signup_no_llevan_el_texto_de_otro_idioma_pegado(string idioma)
    {
        // Un texto traducido a un idioma no latino no debe ser, entero, ASCII (seria el ingles pegado).
        if (idioma is not ("zh" or "ko" or "ka")) return;

        foreach (var (clave, texto) in Leer(idioma).Where(kv => kv.Key.StartsWith("Signup.", StringComparison.Ordinal)))
        {
            if (IgualAlInglesPorNaturaleza.Contains(clave)) continue;
            texto.Any(c => c > 127).Should().BeTrue($"{idioma}/{clave} parece estar en ingles: «{texto}»");
        }
    }

    [Fact]
    public void Todos_los_codigos_de_error_de_SignupAPI_tienen_traduccion_en_los_nueve_idiomas()
    {
        foreach (var idioma in Idiomas)
        {
            var textos = Leer(idioma);
            foreach (var codigo in CodigosDeError)
                textos.Should().ContainKey("Signup.Error." + codigo, $"{idioma}: falta la traduccion del codigo {codigo}");
        }
    }

    // ── El codigo usa claves que existen ────────────────────────────────────

    private static IEnumerable<string> ArchivosDelAlta()
    {
        var root = Root();
        foreach (var carpeta in new[]
                 {
                     "MLMConquerorGlobalEdition.Signups.Client", "MLMConquerorGlobalEdition.Signups",
                     "MLMConquerorGlobalEdition.SharedComponents.Lite"
                 })
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(root, carpeta), "*.*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(f);
                if (ext is not (".razor" or ".cs")) continue;
                var sep = Path.DirectorySeparatorChar;
                if (f.Contains($"{sep}obj{sep}") || f.Contains($"{sep}bin{sep}")) continue;
                yield return f;
            }
        }
    }

    [Fact]
    public void Toda_clave_Signup_que_escribe_el_codigo_existe_en_los_recursos()
    {
        var claves = Leer("en").Keys.ToHashSet(StringComparer.Ordinal);
        var usadas = new SortedSet<string>(StringComparer.Ordinal);
        var literal = new Regex("\"((?:Signup|Lang|Language)\\.[A-Za-z0-9_.]+)\"", RegexOptions.Compiled);

        foreach (var archivo in ArchivosDelAlta())
        {
            foreach (System.Text.RegularExpressions.Match m in literal.Matches(File.ReadAllText(archivo)))
            {
                var clave = m.Groups[1].Value;
                // "Signup.Error." es el prefijo con el que SignupMessages arma Signup.Error.{CODIGO}.
                if (clave.EndsWith('.')) continue;
                usadas.Add(clave);
            }
        }

        usadas.Should().NotBeEmpty();
        usadas.Where(k => !claves.Contains(k)).Should().BeEmpty("el codigo pide estas claves y no estan en los recursos");
    }

    [Fact]
    public void Toda_clave_Signup_de_los_recursos_se_usa_en_algun_sitio()
    {
        var todo = string.Join("\n", ArchivosDelAlta().Select(File.ReadAllText));
        var sinUsar = Leer("en").Keys
            .Where(k => k.StartsWith("Signup.", StringComparison.Ordinal))
            // Las de error por codigo se piden armando la clave (Signup.Error.{codigo}), no escritas enteras.
            .Where(k => !k.StartsWith("Signup.Error.", StringComparison.Ordinal))
            .Where(k => !todo.Contains($"\"{k}\"", StringComparison.Ordinal))
            .ToList();

        sinUsar.Should().BeEmpty("hay textos traducidos que ninguna pantalla pide: sobran o se perdio un uso");
    }
}
