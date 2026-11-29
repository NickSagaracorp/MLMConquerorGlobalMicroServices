namespace MLMConquerorGlobalEdition.RankEngine.DTOs;

public class RankProgressResponse
{
    public string MemberId { get; set; } = string.Empty;
    /// <summary>Rango que califica hoy (RangoActual, la regla del residual); null si no califica ninguno.</summary>
    public RankDefinitionResponse? CurrentRank { get; set; }
    /// <summary>Rango que persigue (RangoActual.Persigue) y contra el que se mide; null si ya esta en el tope.</summary>
    public RankDefinitionResponse? NextRank { get; set; }
    /// <summary>Rango de por vida (mayor SortOrder del historial).</summary>
    public RankDefinitionResponse? LifetimeRank { get; set; }
    public RankMetricsResponse CurrentMetrics { get; set; } = new();
    public RankThresholdProgress? ProgressToNextRank { get; set; }
    public DateTime EvaluatedAt { get; set; }
}
