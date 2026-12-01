namespace MLMConquerorGlobalEdition.SharedKernel.Billing;

/// <summary>
/// Los interruptores de los métodos de pago del alta que decide el negocio desde el admin (Configuración →
/// Métodos de pago del alta). Viven en <c>GlobalParameters</c>, no en appsettings: encender o apagar un
/// método no exige desplegar ni reiniciar. Fallan cerrados: solo un "true" enciende; ausente, vacío o
/// ilegible es apagado.
///
/// Encender un interruptor no basta para que el alta ofrezca el método. SignupAPI exige además lo técnico:
/// la tarjeta, una pasarela que cobre de verdad; Entrax, credenciales completas (o el simulador en
/// Development). Así un clic en el admin nunca abre altas sin cobro.
/// </summary>
public sealed record InterruptoresDePagoDelAlta(bool Tarjeta, bool Entrax, IReadOnlyList<string> PaisesEntrax)
{
    public const string ClaveTarjeta      = "Signup.CardEnabled";
    public const string ClaveEntrax       = "Signup.EntraxEnabled";
    public const string ClavePaisesEntrax = "Signup.EntraxCountries";

    public static readonly IReadOnlyList<string> Claves = [ClaveTarjeta, ClaveEntrax, ClavePaisesEntrax];

    /// <summary>Si no se configuraron países, Entrax es solo para Rusia (cobra en rublos por SBP).</summary>
    public static readonly IReadOnlyList<string> PaisesEntraxPorDefecto = ["RU"];

    public static InterruptoresDePagoDelAlta Apagados { get; } = new(false, false, PaisesEntraxPorDefecto);

    /// <summary>Lee los valores crudos de GlobalParameters (clave → valor).</summary>
    public static InterruptoresDePagoDelAlta Desde(IReadOnlyDictionary<string, string?> valores)
    {
        string? Valor(string clave) => valores.TryGetValue(clave, out var v) ? v : null;
        return new(Encendido(Valor(ClaveTarjeta)), Encendido(Valor(ClaveEntrax)), Paises(Valor(ClavePaisesEntrax)));
    }

    public static bool Encendido(string? valor) => bool.TryParse(valor?.Trim(), out var b) && b;

    /// <summary>"RU, kz;BY" → RU, KZ, BY. Solo códigos de dos letras, sin repetir. Vacío → los de por defecto.</summary>
    public static IReadOnlyList<string> Paises(string? valor)
    {
        var paises = (valor ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToUpperInvariant())
            .Where(p => p.Length == 2 && p.All(char.IsAsciiLetterUpper))
            .Distinct()
            .ToArray();
        return paises.Length > 0 ? paises : PaisesEntraxPorDefecto;
    }

    /// <summary>Cómo se guarda la lista de países en GlobalParameters.</summary>
    public static string TextoDePaises(IEnumerable<string> paises) => string.Join(",", Paises(string.Join(",", paises)));

    public bool EntraxEnElPais(string? iso2)
        => Entrax && !string.IsNullOrWhiteSpace(iso2) && PaisesEntrax.Contains(iso2.Trim().ToUpperInvariant());
}

/// <summary>
/// Lo que el alta ofrece de verdad y por qué (SignupAPI, solo administradores): el interruptor del admin y la
/// parte técnica que SignupAPI comprueba. Lo enseña la pantalla del admin junto a los interruptores.
/// </summary>
public sealed class EstadoDePagosDelAltaDto
{
    public bool TarjetaEncendida       { get; set; }
    /// <summary>La pasarela registrada cobra dinero de verdad (hoy no: es el stub hasta el cobro real con 3DS).</summary>
    public bool PasarelaDeTarjetaCobra { get; set; }
    public bool TarjetaOfrecida        { get; set; }

    public bool EntraxEncendido        { get; set; }
    /// <summary>Credenciales de Entrax completas y con callback https (o el simulador en Development).</summary>
    public bool EntraxListo            { get; set; }
    public bool EntraxSimulado         { get; set; }
    public IReadOnlyList<string> PaisesEntrax { get; set; } = [];
    public bool EntraxOfrecido         { get; set; }
}
