using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Jobs;

/// <summary>Un calculo de comisiones que un job de Hangfire corrio y termino con un error real.</summary>
public sealed class CalculoFallidoException : Exception
{
    public string Calculo { get; }
    public string? Codigo { get; }

    public CalculoFallidoException(string calculo, string? codigo, string? mensaje)
        : base($"{calculo} failed: [{codigo}] {mensaje}")
    {
        Calculo = calculo;
        Codigo = codigo;
    }
}

/// <summary>
/// Que hace un job con el resultado de un calculo. <c>ErrorHandlingBehavior</c> convierte cualquier excepcion en
/// <c>INTERNAL_ERROR</c>, asi que si el job solo lo escribia en el log, Hangfire lo veia terminar bien: sin reintento y
/// sin rastro en el panel. Ahora un error real hace que el job lance (Hangfire lo marca fallido y lo reintenta; los
/// calculos son idempotentes por su marca de periodo). Los resultados esperados no lanzan: el periodo ya calculado,
/// el bono apagado con <c>CommissionTypes.IsActive</c> y los codigos que cada job declara.
/// </summary>
public static class ResultadoDelJob
{
    /// <summary>Codigos que nunca son un error para un job.</summary>
    public static readonly IReadOnlySet<string> Esperados = new HashSet<string>(StringComparer.Ordinal)
    {
        "ALREADY_CALCULATED",
        // Bono apagado con CommissionTypes.IsActive: es una decision, no una falla.
        "NO_BOOST_TYPES",
        "NO_CAR_BONUS_TYPE",
        "NO_PRESIDENTIAL_TYPES"
    };

    /// <summary>True si el resultado es un error real (no exito ni un codigo esperado).</summary>
    public static bool EsError<T>(Result<T> r, params string[] tambienEsperados) =>
        !r.IsSuccess
        && (r.ErrorCode is null || (!Esperados.Contains(r.ErrorCode) && !tambienEsperados.Contains(r.ErrorCode)));

    /// <summary>Lanza <see cref="CalculoFallidoException"/> si el resultado es un error real.</summary>
    public static void LanzarSiEsError<T>(Result<T> r, string calculo, params string[] tambienEsperados)
    {
        if (EsError(r, tambienEsperados)) throw new CalculoFallidoException(calculo, r.ErrorCode, r.Error);
    }
}
