using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using MLMConquerorGlobalEdition.SharedKernel.Billing;

namespace MLMConquerorGlobalEdition.Signups.Client.Localization;

/// <summary>
/// Lo que el alta le dice a la persona cuando algo falla, en su idioma. Una sola pieza para
/// <c>Signup.razor</c>, <c>MemberJoin.razor</c> y <c>EntraxSignupFlow</c>.
/// </summary>
/// <remarks>
/// SignupAPI contesta con un CODIGO (<c>EMAIL_TAKEN</c>, <c>CARD_DECLINED</c>...) y un texto en ingles. El
/// texto no se enseña si el codigo tiene traduccion: el idioma lo pone el cliente, que es quien sabe en cual
/// esta la persona. La clave de cada codigo es <c>Signup.Error.{CODIGO}</c> y esta en los nueve archivos de
/// recursos (una prueba lo exige). Un codigo que aun no tenga clave deja pasar el texto del servidor: peor
/// que traducirlo, pero mejor que esconder el motivo.
/// </remarks>
public static class SignupMessages
{
    /// <summary>Prefijo de las claves de error por codigo: <c>Signup.Error.EMAIL_TAKEN</c>.</summary>
    public const string ErrorKeyPrefix = "Signup.Error.";

    /// <summary>Texto de ultima instancia de un error de alta sin codigo ni texto.</summary>
    public const string GenericKey = "Signup.Error.Generic";

    /// <summary>La API (o su limitador) contesto 429: no trae cuerpo de ApiResponse.</summary>
    public const string TooManyRequestsCode = "TOO_MANY_REQUESTS";

    /// <summary>Error de FluentValidation: el texto del servidor lista campos y reglas.</summary>
    public const string ValidationErrorCode = "VALIDATION_ERROR";

    /// <summary>Error sin otro detalle al crear el pago SBP (cliente).</summary>
    public const string SbpGenericCode = "SBP_GENERIC";

    private static readonly Regex OnlyCoversPattern = new(
        @"^This token only covers: (?<names>.+)\. Please adjust your product selection\.$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>
    /// El mensaje para un fallo de la API. Con codigo conocido, su traduccion; si no, el texto que mando el
    /// servidor; si tampoco hay, el texto de <paramref name="fallbackKey"/>.
    /// </summary>
    public static string FromApi(
        IStringLocalizer l, string? code, string? message, IEnumerable<string>? errors = null,
        string fallbackKey = GenericKey)
    {
        var raw = !string.IsNullOrWhiteSpace(message) ? message : errors?.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));

        if (!string.IsNullOrWhiteSpace(code))
        {
            if (code == ValidationErrorCode)
            {
                var prefix = l["Signup.Error.ValidationPrefix"].Value;
                return string.IsNullOrWhiteSpace(raw) ? prefix : $"{prefix} {raw}";
            }

            var translated = l[ErrorKeyPrefix + code];
            if (!translated.ResourceNotFound) return translated.Value;
        }

        return !string.IsNullOrWhiteSpace(raw) ? raw : l[fallbackKey].Value;
    }

    /// <summary>
    /// El mensaje de la validacion de un token en tiempo real. La API siempre contesta 200 con un texto en
    /// ingles; se reconocen sus tres formas y se traducen: valido, "solo cubre X" y no valido.
    /// </summary>
    public static string Token(IStringLocalizer l, bool valid, string? message)
    {
        if (valid) return l["Signup.Token.Valid"].Value;

        if (!string.IsNullOrWhiteSpace(message))
        {
            var m = OnlyCoversPattern.Match(message);
            if (m.Success) return l["Signup.Token.OnlyCovers", m.Groups["names"].Value].Value;
        }

        return l["Signup.Token.NotValid"].Value;
    }

    /// <summary>El aviso de lo que esta mal en la tarjeta tecleada, para <c>CardPayment.Validate</c>.</summary>
    public static string CardProblem(IStringLocalizer l, CardInputProblem problem) => problem switch
    {
        CardInputProblem.InvalidNumber      => l["Signup.Card.Error.Number"].Value,
        CardInputProblem.MissingExpiryMonth => l["Signup.Card.Error.Month"].Value,
        CardInputProblem.MissingExpiryYear  => l["Signup.Card.Error.Year"].Value,
        _                                   => l["Signup.Card.Error.Cvv"].Value
    };
}
