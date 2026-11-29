using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Features.Comun;

/// <summary>
/// Que periodo puede calcular cada bono, en hora de Nueva York (IDateTimeProvider.Now). Una sola fuente para el
/// Daily Residual, el Matching, el Presidential y el Car, y para sus jobs y el endpoint manual.
/// </summary>
/// <remarks>
/// <para><b>Dia (Daily Residual):</b> lee el estado de HOY (estadisticas, piernas, membresias). Por eso solo se calcula el
/// dia que acaba de cerrar (ayer): un dia futuro o el de hoy aun no cerro (y un dia futuro borraria la foto real con la
/// limpieza de 45 dias), y un dia anterior a ayer se pagaria con datos de hoy, no con los de entonces.</para>
/// <para><b>Dia (Matching):</b> lee pagos ya guardados de ese dia, asi que sirve cualquier dia cerrado (antes de hoy).</para>
/// <para><b>Mes (Presidential y Car):</b> solo meses cerrados (el dia 1 del siguiente ya paso en Nueva York). Un mes en
/// curso o futuro no se calcula: sus pagos lo bloquearian para siempre al cerrarse.</para>
/// <para><b>Sin fecha:</b> el periodo que acaba de cerrar (ayer o el mes anterior), igual que el job.</para>
/// </remarks>
public static class ReglasDePeriodo
{
    public const string PeriodoFuturo     = "FUTURE_PERIOD";
    public const string PeriodoSinCerrar  = "PERIOD_NOT_CLOSED";
    public const string PeriodoViejo      = "PERIOD_NOT_RECOMPUTABLE";
    public const string YaCalculado       = "ALREADY_CALCULATED";
    public const string CalculoEnCurso    = "CALCULATION_IN_PROGRESS";

    /// <summary>El dia que acaba de cerrar a la hora <paramref name="ahora"/> (NY): ayer.</summary>
    public static DateTime DiaCerrado(DateTime ahora) => ahora.Date.AddDays(-1);

    /// <summary>El dia 1 del mes que acaba de cerrar a la hora <paramref name="ahora"/> (NY).</summary>
    public static DateTime MesCerrado(DateTime ahora) => PrimeroDe(ahora).AddMonths(-1);

    public static DateTime PrimeroDe(DateTime d) => new(d.Year, d.Month, 1);

    /// <summary>
    /// El dia del Daily Residual: solo el que acaba de cerrar. Null si se puede; si no, el error con el motivo.
    /// </summary>
    public static Result<CalculationResultResponse>? ValidarDiaDelResidual(DateTime dia, DateTime ahora)
    {
        var hoy = ahora.Date;
        if (dia > hoy)
            return Result<CalculationResultResponse>.Failure(PeriodoFuturo,
                $"{dia:yyyy-MM-dd} is in the future (today is {hoy:yyyy-MM-dd}, New York).");
        if (dia == hoy)
            return Result<CalculationResultResponse>.Failure(PeriodoSinCerrar,
                $"{dia:yyyy-MM-dd} has not closed yet; the daily residual is calculated for the day that just closed ({DiaCerrado(ahora):yyyy-MM-dd}).");
        if (dia < DiaCerrado(ahora))
            return Result<CalculationResultResponse>.Failure(PeriodoViejo,
                $"{dia:yyyy-MM-dd} can no longer be calculated with that day's data (only {DiaCerrado(ahora):yyyy-MM-dd}, the day that just closed, can).");
        return null;
    }

    /// <summary>Un dia ya cerrado (antes de hoy). Null si se puede.</summary>
    public static Result<CalculationResultResponse>? ValidarDiaCerrado(DateTime dia, DateTime ahora)
    {
        var hoy = ahora.Date;
        if (dia > hoy)
            return Result<CalculationResultResponse>.Failure(PeriodoFuturo,
                $"{dia:yyyy-MM-dd} is in the future (today is {hoy:yyyy-MM-dd}, New York).");
        if (dia == hoy)
            return Result<CalculationResultResponse>.Failure(PeriodoSinCerrar, $"{dia:yyyy-MM-dd} has not closed yet.");
        return null;
    }

    /// <summary>Un mes cerrado (<paramref name="mes"/> es su dia 1). Null si se puede.</summary>
    public static Result<CalculationResultResponse>? ValidarMesCerrado(DateTime mes, DateTime ahora)
    {
        var actual = PrimeroDe(ahora);
        if (mes > actual)
            return Result<CalculationResultResponse>.Failure(PeriodoFuturo,
                $"{mes:yyyy-MM} is in the future (current month {actual:yyyy-MM}, New York).");
        if (mes == actual)
            return Result<CalculationResultResponse>.Failure(PeriodoSinCerrar,
                $"{mes:yyyy-MM} has not closed yet; only closed months are calculated.");
        return null;
    }

    /// <summary>
    /// Fecha de pago de un bono mensual (Presidential y Car): <c>PaymentDelayDays</c> dias despues del ultimo dia del mes
    /// calculado. Con 15 (el valor de los dos), el dia 15 del mes siguiente en cualquier mes, como dice la descripcion
    /// ("Paid on the 15th"). Con 0, el ultimo dia del mes calculado. Negativo cuenta como 0.
    /// </summary>
    public static DateTime FechaDePagoMensual(DateTime mes, int paymentDelayDays)
        => PrimeroDe(mes).AddMonths(1).AddDays(-1).AddDays(Math.Max(0, paymentDelayDays));

    /// <summary>El ultimo segundo del dia: la fecha con que se gana algo de un dia ya cerrado.</summary>
    public static DateTime FinDelDia(DateTime dia) => dia.Date.AddDays(1).AddSeconds(-1);
}
