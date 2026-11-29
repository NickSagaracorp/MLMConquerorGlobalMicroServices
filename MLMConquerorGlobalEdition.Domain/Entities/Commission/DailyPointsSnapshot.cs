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
}
