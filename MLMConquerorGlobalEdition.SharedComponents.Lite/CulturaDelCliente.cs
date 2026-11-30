using System.Globalization;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.SharedComponents.Lite;

/// <summary>
/// Fija la cultura de una aplicacion WebAssembly al arrancar. El navegador no puede leer la cookie de
/// idioma (es <c>HttpOnly</c>: solo la lee el servidor), asi que el servidor decide el idioma de la
/// peticion y se lo pasa al cliente en su <c>appsettings.json</c>; aqui se aplica.
/// </summary>
public static class CulturaDelCliente
{
    /// <summary>Clave del <c>appsettings.json</c> del cliente donde el servidor escribe el idioma.</summary>
    public const string ConfigurationKey = "Culture";

    /// <summary>
    /// Pone la cultura de los hilos y de la actual. <paramref name="cultureName"/> llega del servidor
    /// (es-ES, ko-KR...); lo que no sea una de las nueve cae al ingles, igual que en el servidor.
    /// </summary>
    /// <returns>La cultura aplicada.</returns>
    public static CultureInfo Aplicar(string? cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(
            LanguageCodeMapper.ToCultureName(LanguageCodeMapper.ToAppCode(cultureName)));

        // Los dos de los hilos nuevos y los del hilo actual: en WebAssembly el codigo de la aplicacion corre en
        // el hilo principal, que ya existe cuando se llega aqui.
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return culture;
    }
}
