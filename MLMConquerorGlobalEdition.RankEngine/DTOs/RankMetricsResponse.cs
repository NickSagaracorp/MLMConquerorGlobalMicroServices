namespace MLMConquerorGlobalEdition.RankEngine.DTOs;

/// <summary>
/// Metricas de la barra de progreso, de la misma foto con la que se evalua el rango (RankQualificationService).
/// </summary>
public class RankMetricsResponse
{
    /// <summary>MemberStatistics.PersonalPoints (lo que aportan sus suscripciones activas), el eje PersonalPoints.</summary>
    public int PersonalPoints { get; set; }
    public decimal TotalTeamPoints { get; set; }
    public decimal LeftLegPoints { get; set; }
    public decimal RightLegPoints { get; set; }

    /// <summary>Dual Team elegible para el rango que persigue: cada pierna hasta su tope y la suma hasta el umbral.</summary>
    public decimal QualifyingTeamPoints { get; set; }

    /// <summary>Enrollment Team bruto: la suma de sus ramas, sin topes.</summary>
    public int EnrollmentTeamPoints { get; set; }

    /// <summary>Enrollment Team elegible para el rango que persigue: cada rama hasta su tope y la suma hasta el umbral.</summary>
    public int QualifyingEnrollmentTeamPoints { get; set; }

    /// <summary>Personal Customer Points — the universal gate's personal-points input.</summary>
    public int PersonalCustomerPoints { get; set; }

    /// <summary>Si pasa la puerta universal.</summary>
    public bool MeetsGate { get; set; }

    public int PlacementQualifiedTeamMembers { get; set; }
    public int EnrollmentQualifiedTeamMembers { get; set; }
    public int SponsoredMembers { get; set; }
    public int ExternalMembers { get; set; }
    public decimal SalesVolume { get; set; }
}
