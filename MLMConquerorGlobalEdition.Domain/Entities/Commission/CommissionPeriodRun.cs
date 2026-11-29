using MLMConquerorGlobalEdition.Domain.Entities.General;

namespace MLMConquerorGlobalEdition.Domain.Entities.Commission;

/// <summary>
/// Marca de que el calculo de un bono por periodo (semana del Boost, mes del Car o del Presidential, dia del Daily
/// Residual o del Matching) ya corrio, aunque no haya pagado a nadie. Sin ella, un periodo sin pagos no dejaba rastro y el barrido lo recalculaba
/// completo cada vez. Una fila por (Bono, InicioDelPeriodo).
/// </summary>
public class CommissionPeriodRun : AuditChangesLongKey
{
    public const string Boost = "Boost";
    public const string Car   = "Car";
    public const string Presidential = "Presidential";
    /// <summary>Dia del Daily Residual (PeriodStart = el dia). Se escribe en el mismo guardado que los pagos.</summary>
    public const string DailyResidual = "DailyResidual";
    /// <summary>Dia del Matching Bonus (PeriodStart = el dia).</summary>
    public const string Matching = "Matching";
    /// <summary>Un dia evaluado del Rank Achievement Bonus (PeriodStart = el dia). Sirve para saber que dias no corrio.</summary>
    public const string RankAchievement = "RankAchievement";

    /// <summary>Que bono: <see cref="Boost"/>, <see cref="Car"/>, <see cref="Presidential"/>, <see cref="DailyResidual"/> o
    /// <see cref="Matching"/> (maximo 20 caracteres).</summary>
    public string Bonus { get; set; } = string.Empty;

    /// <summary>Lunes de la semana (Boost), dia 1 del mes (Car, Presidential) o el dia (Daily Residual, Matching).</summary>
    public DateTime PeriodStart { get; set; }

    public int RecordsCreated { get; set; }
    public decimal TotalAmount { get; set; }
}
