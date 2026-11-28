namespace MLMConquerorGlobalEdition.Domain.Enums;

public enum CommissionEarningStatus
{
    Pending = 1,
    Paid = 2,
    Cancelled = 3,

    /// <summary>
    /// Segunda mitad del Fast Start Bonus o del Boost Bonus esperando la recompra del miembro que la
    /// genero (plan p. 4 y 8). No se paga: si la recompra llega antes de <c>RebillDeadline</c> pasa a
    /// Pending; si no, a Cancelled.
    /// </summary>
    OnHold = 4
}
