namespace MLMConquerorGlobalEdition.RankEngine.DTOs;

public class RankThresholdProgress
{
    public double PersonalPointsPercent { get; set; }
    public double TeamPointsPercent { get; set; }
    public double EnrollmentTeamPercent { get; set; }
    /// <summary>Patrocinados contra el minimo de la puerta universal (informativo: la puerta tiene dos caminos).</summary>
    public double SponsoredMembersPercent { get; set; }
    public double ExternalMembersPercent { get; set; }
    public double SalesVolumePercent { get; set; }
    /// <summary>Puerta universal: 100 si la pasa; si no, el camino mas adelantado (menos de 100).</summary>
    public double GatePercent { get; set; }
    /// <summary>Si califica el rango medido (la misma evaluacion que el motor).</summary>
    public bool Qualifies { get; set; }
    /// <summary>Promedio de los ejes activos y la puerta; 100 solo si califica.</summary>
    public double OverallPercent { get; set; }
}
