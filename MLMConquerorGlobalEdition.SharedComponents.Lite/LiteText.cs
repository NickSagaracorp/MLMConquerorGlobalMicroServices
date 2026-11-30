using Microsoft.AspNetCore.Components;

namespace MLMConquerorGlobalEdition.SharedComponents.Lite;

/// <summary>
/// Ayudas para textos traducidos con partes que no son texto plano (enlaces, negritas).
/// </summary>
public static class LiteText
{
    /// <summary>
    /// Pinta una plantilla traducida (<c>"Acepto {0} y {1}."</c>) poniendo un fragmento en cada marcador.
    /// El orden de los marcadores lo decide el idioma: cada traduccion los coloca donde su gramatica los
    /// pide, y aqui salen en el sitio que la plantilla indica, sea cual sea su orden.
    /// </summary>
    /// <remarks>
    /// El texto de la plantilla y de los fragmentos se escribe como texto (se codifica), nunca como HTML:
    /// un correo o un nombre con signos &lt; &gt; no inyecta marcado.
    /// </remarks>
    public static RenderFragment Slots(string template, params RenderFragment[] slots) => builder =>
    {
        var i = 0;
        var seq = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf('{', i);
            if (open < 0) break;
            var close = template.IndexOf('}', open + 1);
            if (close < 0) break;

            if (int.TryParse(template.AsSpan(open + 1, close - open - 1), out var index)
                && index >= 0 && index < slots.Length)
            {
                if (open > i) builder.AddContent(seq++, template[i..open]);
                builder.AddContent(seq++, slots[index]);
                i = close + 1;
            }
            else
            {
                // No es un marcador de esta plantilla: se deja tal cual.
                builder.AddContent(seq++, template[i..(close + 1)]);
                i = close + 1;
            }
        }
        if (i < template.Length) builder.AddContent(seq++, template[i..]);
    };

    /// <summary>Un fragmento de texto plano (para <see cref="Slots"/>).</summary>
    public static RenderFragment Text(string? text) => b => b.AddContent(0, text);

    /// <summary>Un fragmento de texto en negrita (para <see cref="Slots"/>).</summary>
    public static RenderFragment Strong(string? text) => b =>
    {
        b.OpenElement(0, "strong");
        b.AddContent(1, text);
        b.CloseElement();
    };

    /// <summary>Un enlace que abre en otra pestana (para <see cref="Slots"/>).</summary>
    public static RenderFragment Link(string? text, string href = "#") => b =>
    {
        b.OpenElement(0, "a");
        b.AddAttribute(1, "href", href);
        b.AddAttribute(2, "target", "_blank");
        b.AddAttribute(3, "rel", "noopener");
        b.AddContent(4, text);
        b.CloseElement();
    };
}
