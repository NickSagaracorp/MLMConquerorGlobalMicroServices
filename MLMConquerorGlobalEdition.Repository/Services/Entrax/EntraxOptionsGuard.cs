namespace MLMConquerorGlobalEdition.Repository.Services.Entrax;

/// <summary>
/// Se ejecuta al arrancar SignupAPI. Encender Entrax es cosa del admin y puede pasar en cualquier momento, así
/// que la guarda no depende de si está encendido: revisa que lo técnico no esté a medias. Fuera de Development
/// NO arranca con credenciales a medias, con credenciales y BaseUrl sin https, ni con el simulador (UseFake).
/// Sin credenciales arranca: el alta simplemente no ofrece Entrax (<see cref="EntraxOptions.Listo"/>) aunque el
/// admin lo encienda. Con credenciales sin CallbackUrl https solo avisa: tampoco se ofrece. Las credenciales no
/// se quitan al apagarlo: el barrido sigue liquidando con ellas los pagos en vuelo.
/// </summary>
public static class EntraxOptionsGuard
{
    /// <summary>Lo que impide arrancar fuera de Development (en Development solo se avisa).</summary>
    public static IReadOnlyList<string> Problems(EntraxOptions o, bool isDevelopment)
    {
        var problems = new List<string>();

        if (o.UseFake && !isDevelopment)
            problems.Add("Entrax:UseFake solo se permite en Development.");

        if (o.UseFake && isDevelopment)
            return problems;

        if (string.IsNullOrWhiteSpace(o.KeyId) && string.IsNullOrWhiteSpace(o.Secret))
            return problems;

        if (string.IsNullOrWhiteSpace(o.KeyId))       problems.Add("Entrax:KeyId está vacío (hay Secret: credenciales a medias).");
        if (string.IsNullOrWhiteSpace(o.Secret))      problems.Add("Entrax:Secret está vacío (hay KeyId: credenciales a medias).");
        if (!EntraxOptions.EsHttpsAbsoluta(o.BaseUrl)) problems.Add("Entrax:BaseUrl debe ser una URL https absoluta.");
        return problems;
    }

    /// <summary>Avisos que no impiden arrancar: con ellos el alta no ofrece Entrax aunque el admin lo encienda.</summary>
    public static IReadOnlyList<string> Avisos(EntraxOptions o)
    {
        if (o.Listo) return [];
        return string.IsNullOrWhiteSpace(o.KeyId) && string.IsNullOrWhiteSpace(o.Secret)
            ? ["Entrax sin credenciales: el alta no lo ofrece aunque el admin lo encienda."]
            : ["Entrax:CallbackUrl debe ser una URL https absoluta: el alta no lo ofrece aunque el admin lo encienda."];
    }

    public static void ThrowIfInvalid(EntraxOptions o, bool isDevelopment)
    {
        var problems = Problems(o, isDevelopment);
        if (problems.Count == 0 || isDevelopment) return;

        throw new InvalidOperationException("[Entrax] Configuración inválida: " + string.Join(" ", problems));
    }
}
