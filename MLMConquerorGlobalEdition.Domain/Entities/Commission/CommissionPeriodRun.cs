using MLMConquerorGlobalEdition.Domain.Entities.General;

namespace MLMConquerorGlobalEdition.Domain.Entities.Commission;

/// <summary>
/// Marca de que el calculo de un bono por periodo (semana del Boost, mes del Car) ya corrio, aunque no
/// haya pagado a nadie. Sin ella, un periodo sin pagos no dejaba rastro y el barrido lo recalculaba
/// completo cada vez. Una fila por (Bono, InicioDelPeriodo).
/// </summary>
public class CommissionPeriodRun : AuditChangesLongKey
{
    public const string Boost = "Boost";
    public const string Car   = "Car";

    /// <summary>Que bono: <see cref="Boost"/> o <see cref="Car"/>.</summary>
    public string Bonus { get; set; } = string.Empty;

    /// <summary>Lunes de la semana (Boost) o dia 1 del mes (Car).</summary>
    public DateTime PeriodStart { get; set; }

    public int RecordsCreated { get; set; }
    public decimal TotalAmount { get; set; }
}
