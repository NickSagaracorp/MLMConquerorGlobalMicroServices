using Microsoft.Extensions.Configuration;

namespace MLMConquerorGlobalEdition.Repository.Services.Entrax;

/// <summary>
/// Configuración técnica de Entrax (sección "Entrax"). KeyId y Secret NUNCA van en el appsettings.json base:
/// variables de entorno (Entrax__KeyId, Entrax__Secret) o el almacén de secretos del entorno.
///
/// Encenderlo en el alta y en qué países NO está aquí: lo decide el admin (GlobalParameters
/// Signup.EntraxEnabled y Signup.EntraxCountries, ver InterruptoresDePagoDelAlta). Esta clase solo dice si
/// lo técnico está listo (<see cref="Listo"/>); el alta lo ofrece cuando las dos cosas se cumplen.
/// </summary>
public sealed class EntraxOptions
{
    public const string Section        = "Entrax";
    public const string DefaultBaseUrl = "https://entrax.pro/api/v1/cash-register";

    public string  BaseUrl     { get; set; } = DefaultBaseUrl;
    public string? KeyId       { get; set; }
    public string? Secret      { get; set; }

    /// <summary>URL pública https de POST api/v1/signups/entrax/callback.</summary>
    public string? CallbackUrl { get; set; }

    /// <summary>Solo Development: registra FakeEntraxClient en lugar del cliente real.</summary>
    public bool UseFake { get; set; }

    /// <summary>Antigüedad máxima del timestamp de un callback. Nunca menos de 40 (Entrax reintenta 35 min).</summary>
    public int CallbackToleranceMinutes { get; set; } = 60;

    /// <summary>Durante cuánto tiempo tras caducar se sigue mirando si un QR se pagó tarde.</summary>
    public int LatePaymentWindowMinutes { get; set; } = 120;

    /// <summary>
    /// Minutos tras ExpiresAt a partir de los cuales el barrido cierra en local como Expired un QR del
    /// que Entrax no da noticia (caído, sin credenciales o todavía "pending"). Así el pedido no se queda
    /// en Processing para siempre; los pagos tardíos los sigue mirando LatePaymentWindowMinutes.
    /// </summary>
    public int LocalExpiryGraceMinutes { get; set; } = 10;

    /// <summary>Segundos mínimos entre dos consultas a Entrax del mismo pago desde la pantalla.</summary>
    public int PollThrottleSeconds { get; set; } = 15;

    /// <summary>Pagos que consulta el barrido en cada pasada (límite de Entrax: 100/min por IP).</summary>
    public int SweepBatchSize { get; set; } = 50;

    public TimeSpan CallbackTolerance => TimeSpan.FromMinutes(Math.Max(40, CallbackToleranceMinutes));
    public TimeSpan PollThrottle      => TimeSpan.FromSeconds(Math.Max(5, PollThrottleSeconds));
    public TimeSpan LatePaymentWindow => TimeSpan.FromMinutes(Math.Max(0, LatePaymentWindowMinutes));
    public TimeSpan LocalExpiryGrace  => TimeSpan.FromMinutes(Math.Max(1, LocalExpiryGraceMinutes));

    /// <summary>
    /// Lo técnico está listo para cobrar: el simulador (solo Development: la guarda impide arrancar con él
    /// fuera) o credenciales completas con BaseUrl y CallbackUrl https. Sin esto el alta no ofrece Entrax
    /// aunque el admin lo encienda.
    /// </summary>
    public bool Listo
        => UseFake
        || (!string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(Secret)
            && EsHttpsAbsoluta(BaseUrl) && EsHttpsAbsoluta(CallbackUrl));

    internal static bool EsHttpsAbsoluta(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    public static EntraxOptions FromConfiguration(IConfiguration configuration)
        => configuration.GetSection(Section).Get<EntraxOptions>() ?? new EntraxOptions();
}
