namespace MLMConquerorGlobalEdition.Billing.Services.CardGateway;

/// <summary>
/// <c>Billing:Spreedly</c> en appsettings. Hoy solo el ambiente: qué fila de ApiCredential ("Sandbox" o
/// "Production") usa <see cref="SpreedlyCardGatewayService"/>.
///
/// Antes las filas se buscaban solo por ServiceKey y, con fila de Sandbox y de Production a la vez, se cobraba con
/// una cualquiera. Ahora el ambiente es obligatorio y explícito:
///   - Development: si no se configura, "Sandbox" (nunca se cobra en producción desde una máquina de desarrollo).
///   - Fuera de Development: hay que ponerlo (variable Billing__Spreedly__Environment). Si falta o no es
///     Sandbox/Production, el cobro con tarjeta falla con SPREEDLY_ENVIRONMENT_NOT_CONFIGURED.
///
/// No se valida al arrancar a propósito: Billing también hace pagos, eWallet y compra de tokens, y la tarjeta está
/// apagada hasta el cobro real con 3DS; tumbar el servicio entero por un ajuste de la tarjeta sería peor que fallar
/// cerrado solo en el cobro con tarjeta. Mismo criterio que los pagos (PaymentGatewayInfo.Environment).
/// </summary>
public sealed class OpcionesSpreedly
{
    public const string Seccion = "Billing:Spreedly";

    public const string Sandbox    = "Sandbox";
    public const string Production = "Production";

    /// <summary>"Sandbox" o "Production", ya resuelto por <see cref="Resolver"/>. Vacío o inválido = sin configurar.</summary>
    public string? Environment { get; set; }

    /// <summary>True si <see cref="Environment"/> es uno de los dos ambientes válidos.</summary>
    public bool Configurado => Environment is Sandbox or Production;

    /// <summary>
    /// Normaliza el valor de configuración: acepta "sandbox"/"production" sin importar mayúsculas; vacío es
    /// "Sandbox" solo en Development. Cualquier otro valor se devuelve tal cual para que el error lo nombre.
    /// </summary>
    public static string? Resolver(string? configurado, bool esDevelopment)
    {
        var v = configurado?.Trim();
        if (string.IsNullOrEmpty(v)) return esDevelopment ? Sandbox : null;
        if (string.Equals(v, Sandbox, StringComparison.OrdinalIgnoreCase))    return Sandbox;
        if (string.Equals(v, Production, StringComparison.OrdinalIgnoreCase)) return Production;
        return v;
    }
}
