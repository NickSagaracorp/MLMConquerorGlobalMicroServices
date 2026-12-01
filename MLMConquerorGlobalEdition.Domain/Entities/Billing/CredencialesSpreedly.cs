using MLMConquerorGlobalEdition.Domain.Enums;

namespace MLMConquerorGlobalEdition.Domain.Entities.Billing;

/// <summary>
/// Unico sitio donde se dice que columna de <see cref="ApiCredential"/> guarda cada dato de Spreedly.
/// No hay columnas propias de Spreedly: se reutilizan las genericas de la fila, asi que quien lea o
/// escriba estas credenciales (Billing, el AdminAPI y la pagina Billing -> Credentials) pasa por aqui
/// y nunca por cadenas sueltas.
///
/// Fila <c>ServiceKey = "Spreedly"</c> (una por ambiente: Sandbox / Production):
///   - <see cref="ApiCredential.ApiKeyEncrypted"/>           = Environment key
///   - <see cref="ApiCredential.SecretKeyEncrypted"/>        = Access secret
///   - <see cref="ApiCredential.AdditionalSecretEncrypted"/> = SCA provider key (3DS Global)
///
/// Fila de cada procesador que va por Spreedly (ServiceKey = nombre del <see cref="CardProcessor"/>):
///   - <see cref="ApiCredential.SpreedlyGatewayTokenEncrypted"/> = gateway token que Spreedly asigna
///     al dar de alta ese procesador dentro de Spreedly.
///
/// Todos los valores se guardan cifrados ("ENC:..."), como cualquier secreto de ApiCredential.
/// </summary>
public static class CredencialesSpreedly
{
    /// <summary>ServiceKey de la fila con las credenciales de la cuenta de Spreedly.</summary>
    public const string ServiceKey = "Spreedly";

    // ── Rotulos tal como los nombra el panel de Spreedly ───────────────────

    public const string RotuloEnvironmentKey  = "Environment key";
    public const string RotuloAccessSecret    = "Access secret";
    public const string RotuloScaProviderKey  = "SCA provider key";
    public const string RotuloGatewayToken    = "Spreedly gateway token";

    // ── Columna que guarda cada dato (para documentacion y mensajes) ───────

    public const string ColumnaEnvironmentKey = nameof(ApiCredential.ApiKeyEncrypted);
    public const string ColumnaAccessSecret   = nameof(ApiCredential.SecretKeyEncrypted);
    public const string ColumnaScaProviderKey = nameof(ApiCredential.AdditionalSecretEncrypted);
    public const string ColumnaGatewayToken   = nameof(ApiCredential.SpreedlyGatewayTokenEncrypted);

    // ── Lectura de la fila (valores cifrados; descifrar es cosa del llamador) ─

    public static string? EnvironmentKeyCifrada(ApiCredential fila) => fila.ApiKeyEncrypted;
    public static string? AccessSecretCifrado(ApiCredential fila)   => fila.SecretKeyEncrypted;
    public static string? ScaProviderKeyCifrada(ApiCredential fila) => fila.AdditionalSecretEncrypted;
    public static string? GatewayTokenCifrado(ApiCredential fila)   => fila.SpreedlyGatewayTokenEncrypted;

    /// <summary>
    /// ServiceKeys de los procesadores que cobran a traves de Spreedly. Hoy son todos los del enum
    /// <see cref="CardProcessor"/>: el CardGatewayResolver de Billing resuelve cualquier procesador al
    /// SpreedlyCardGatewayService, que busca la fila con ServiceKey = nombre del procesador.
    /// </summary>
    public static IReadOnlyList<string> ProcesadoresPorSpreedly { get; } = Enum.GetNames<CardProcessor>();

    /// <summary>True si la fila es la de la cuenta de Spreedly.</summary>
    public static bool EsCuentaSpreedly(string? serviceKey) =>
        string.Equals(serviceKey, ServiceKey, StringComparison.Ordinal);

    /// <summary>True si la fila es de un procesador que va por Spreedly y por tanto lleva gateway token.</summary>
    public static bool VaPorSpreedly(string? serviceKey) =>
        serviceKey is not null && ProcesadoresPorSpreedly.Contains(serviceKey, StringComparer.Ordinal);

    /// <summary>
    /// Que le falta a la fila para que Spreedly pueda cobrar, a partir de los indicadores "cargado / no
    /// cargado" del metadata (nunca de los valores). Vacio si no falta nada o si la fila no es de Spreedly.
    /// </summary>
    public static IReadOnlyList<string> Faltantes(
        string? serviceKey,
        bool tieneApiKey, bool tieneSecretKey, bool tieneAdditionalSecret, bool tieneGatewayToken)
    {
        var faltan = new List<string>();

        if (EsCuentaSpreedly(serviceKey))
        {
            if (!tieneApiKey)           faltan.Add(RotuloEnvironmentKey);
            if (!tieneSecretKey)        faltan.Add(RotuloAccessSecret);
            if (!tieneAdditionalSecret) faltan.Add(RotuloScaProviderKey);
        }
        else if (VaPorSpreedly(serviceKey))
        {
            if (!tieneGatewayToken) faltan.Add(RotuloGatewayToken);
        }

        return faltan;
    }
}
