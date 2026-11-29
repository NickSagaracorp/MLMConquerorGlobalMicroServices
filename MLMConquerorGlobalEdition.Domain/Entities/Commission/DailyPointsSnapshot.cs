using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Enums;

namespace MLMConquerorGlobalEdition.Domain.Entities.Commission;

/// <summary>
/// Foto diaria de los puntos de cada miembro del arbol, tomada por el residual nocturno con los mismos numeros con los
/// que decidio el pago de ese dia. Va un renglon por miembro y dia, activos o no: una pierna cancelada sigue teniendo
/// puntos debajo, y el ambassador necesita verlos en los dias pasados. Se conservan
/// <c>DailyPointsSnapshotWriter.DiasQueSeGuardan</c> dias.
/// </summary>
/// <remarks>
/// Lo que pasa durante el dia (un upgrade y un downgrade el mismo dia) no cambia la foto: es el valor al corte. El dia
/// de hoy, que aun no tiene corte, se calcula en vivo.
/// </remarks>
public class DailyPointsSnapshot
{
    /// <summary>El dia del corte (columna date). Parte de la clave y columna de particion.</summary>
    public DateTime SnapshotDate { get; set; }

    public string MemberId { get; set; } = string.Empty;

    public MemberType          MemberType    { get; set; }
    public MemberAccountStatus AccountStatus { get; set; }

    /// <summary>Nivel de la membresia activa mas alta al corte; null si no tenia ninguna activa.</summary>
    public int? MembershipLevelId { get; set; }

    /// <summary>Si pasaba la puerta universal (puntos de clientes personales y patrocinados).</summary>
    public bool MeetsGate              { get; set; }
    public int  PersonalCustomerPoints { get; set; }
    public int  PersonalPoints         { get; set; }

    /// <summary>Puntos de cada pierna del Dual Team, sin topes.</summary>
    public int LeftLegPoints  { get; set; }
    public int RightLegPoints { get; set; }

    /// <summary>Puntos del Enrollment Team del miembro (MemberStatistics.EnrollmentPoints), sin topes.</summary>
    public int EnrollmentPoints { get; set; }

    /// <summary>El rango actual que calificaba ese dia; null si no calificaba ninguno.</summary>
    public int? QualifiedRankId { get; set; }

    /// <summary>Puntos que contaron para el rango calificado, con los topes por pierna y por rama (0 sin rango).</summary>
    public int EligibleDualTeamPoints       { get; set; }
    public int EligibleEnrollmentTeamPoints { get; set; }

    /// <summary>Lo que gano de residual ese dia (0 si no cobro).</summary>
    public decimal ResidualAmount { get; set; }

    // ── Donde estaba en los arboles ese dia ─────────────────────────────────────────────────────────────────────

    /// <summary>Su sponsor en el Enrollment Tree (GenealogyTree.ParentMemberId); null en la raiz o fuera del arbol.</summary>
    public string? EnrollmentSponsorId { get; set; }

    /// <summary>Su upline directo en el Dual Team (DualTeamTree.ParentMemberId); null en la raiz o sin colocar.</summary>
    public string? DualUplineId { get; set; }

    /// <summary>De que pierna de su upline es; null sin upline.</summary>
    public TreeSide? DualSide { get; set; }

    /// <summary>
    /// El rango que perseguia: el siguiente por encima del que calificaba (el mas bajo si no calificaba ninguno; el
    /// mas alto si ya lo era). Null si no es ambassador.
    /// </summary>
    public int? PursuedRankId { get; set; }

    /// <summary>
    /// Lo que su pierna le daba a su upline del Dual Team para el rango que el upline perseguia: la pierna del upline
    /// de este lado hasta el tope por pierna de ese rango (0 si el rango no pide Dual Team o no hay upline).
    /// </summary>
    public int DualTeamPointsToUpline { get; set; }

    /// <summary>
    /// Lo que su rama le daba a su sponsor para el rango que el sponsor perseguia: sus EnrollmentPoints hasta el tope
    /// por rama de ese rango (0 si el rango no pide Enrollment Team o no hay sponsor).
    /// </summary>
    public int EnrollmentPointsToUpline { get; set; }

    // ── Sus estadisticas al corte (MemberStatistics) ────────────────────────────────────────────────────────────

    public int     ExternalCustomerPoints              { get; set; }
    public int     DualTeamSize                        { get; set; }
    public int     EnrollmentTeamSize                  { get; set; }
    public int     EnrollmentQualifiedTeamMembers      { get; set; }
    public int     DualTeamPoints                      { get; set; }
    public int     QualifiedSponsoredMembers           { get; set; }
    public int     QualifiedSponsoredExternalCustomers { get; set; }
    public int     EnrollmentTeamGrowth                { get; set; }
    public int     DualTeamGrowth                      { get; set; }
    public int     EnrollmentTeamPointsGrowth          { get; set; }
    public int     DualTeamPointsGrowth                { get; set; }
    public decimal CurrentWeekIncomeGrowth             { get; set; }
    public decimal CurrentMonthIncomeGrowth            { get; set; }
    public decimal CurrentYearIncomeGrowth             { get; set; }
}
