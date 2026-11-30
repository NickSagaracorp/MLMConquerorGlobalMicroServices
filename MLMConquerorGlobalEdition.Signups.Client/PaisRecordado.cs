using Microsoft.JSInterop;

namespace MLMConquerorGlobalEdition.Signups.Client;

/// <summary>
/// El pais elegido en el alta, recordado en el sessionStorage de la pestana. Cambiar de idioma recarga la
/// pagina entera (el selector va a /culture); sin esto el modal de pais volvia a abrirse, tapaba la cabecera
/// y no dejaba volver a cambiar el idioma. Solo la pestana: una visita nueva vuelve a preguntar el pais.
/// </summary>
/// <remarks>
/// En el prepintado del servidor no hay JavaScript: la llamada falla y se trata como "sin pais recordado".
/// </remarks>
public static class PaisRecordado
{
    public const string Clave = "signup.pais";

    public static async Task GuardarAsync(IJSRuntime js, string? iso2)
    {
        if (string.IsNullOrWhiteSpace(iso2)) return;
        try { await js.InvokeVoidAsync("sessionStorage.setItem", Clave, iso2); }
        catch { /* best-effort: sin JS (prepintado) o sin almacenamiento */ }
    }

    public static async Task<string?> LeerAsync(IJSRuntime js)
    {
        try { return await js.InvokeAsync<string?>("sessionStorage.getItem", Clave); }
        catch { return null; }
    }
}
