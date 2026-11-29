namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.Commissions;

/// <summary>
/// Marcar comisiones como pagadas SIN mover dinero (POST /admin/commissions/pay): solo SuperAdmin, con motivo, y queda
/// una fila de auditoria por comision. El pago real va por el payout.
/// </summary>
public class PayCommissionsRequest
{
    public List<string> CommissionIds { get; set; } = new();

    /// <summary>Por que se marca pagado sin desembolso (obligatorio; queda en la auditoria).</summary>
    public string? Reason { get; set; }
}
