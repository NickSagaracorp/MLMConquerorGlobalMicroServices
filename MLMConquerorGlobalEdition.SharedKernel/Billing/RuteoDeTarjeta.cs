namespace MLMConquerorGlobalEdition.SharedKernel.Billing;

/// <summary>Quién decide por qué gateway sale un cobro con tarjeta.</summary>
public enum ModoDeRuteoDeTarjeta
{
    /// <summary>
    /// Spreedly elige el gateway con sus Workflows (Default Workflow del entorno, o el workflow key de la fila
    /// Spreedly). El MLM manda todo cobro con tarjeta a Spreedly sin gateway token. Es el modo por defecto.
    /// </summary>
    Spreedly = 0,

    /// <summary>
    /// El motor de ruteo propio de Billing (reglas por país/grupo/marca, splits, CurrencyPolicy, fallbacks).
    /// Queda como alternativa: no se borra, se apaga.
    /// </summary>
    Rules = 1
}

/// <summary>
/// El interruptor <c>Billing.CardRouting</c> de GlobalParameters. Decisión de Nick (30-nov-2026): el ruteo
/// entre gateways lo hace Spreedly, no el MLM (hacerlo nosotros sale más caro y complicado). Se cambia en el
/// admin (Billing → Gateways), sin desplegar.
///
/// Solo "Rules" enciende el motor propio; ausente, vacío o ilegible es <see cref="ModoDeRuteoDeTarjeta.Spreedly"/>.
/// </summary>
public static class RuteoDeTarjeta
{
    public const string Clave = "Billing.CardRouting";

    public const string ValorSpreedly = "Spreedly";
    public const string ValorRules    = "Rules";

    public const ModoDeRuteoDeTarjeta PorDefecto = ModoDeRuteoDeTarjeta.Spreedly;

    /// <summary>Lee el valor crudo de GlobalParameters. Cualquier cosa que no sea "Rules" es Spreedly.</summary>
    public static ModoDeRuteoDeTarjeta Desde(string? valor)
        => string.Equals(valor?.Trim(), ValorRules, StringComparison.OrdinalIgnoreCase)
            ? ModoDeRuteoDeTarjeta.Rules
            : PorDefecto;

    /// <summary>Lectura estricta, para validar lo que manda el admin: solo "Spreedly" o "Rules".</summary>
    public static bool TryParse(string? valor, out ModoDeRuteoDeTarjeta modo)
    {
        var v = valor?.Trim();
        if (string.Equals(v, ValorSpreedly, StringComparison.OrdinalIgnoreCase)) { modo = ModoDeRuteoDeTarjeta.Spreedly; return true; }
        if (string.Equals(v, ValorRules, StringComparison.OrdinalIgnoreCase))    { modo = ModoDeRuteoDeTarjeta.Rules;    return true; }
        modo = PorDefecto;
        return false;
    }

    /// <summary>Cómo se guarda en GlobalParameters.</summary>
    public static string Texto(ModoDeRuteoDeTarjeta modo)
        => modo == ModoDeRuteoDeTarjeta.Rules ? ValorRules : ValorSpreedly;
}
