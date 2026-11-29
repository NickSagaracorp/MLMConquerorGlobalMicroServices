namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.RankRequirements;

/// <summary>Panel global de rangos del admin (/admin/config/ranks/dashboard): resumen y una fila por rango activo.</summary>
public class RankDashboardDto
{
    public RankDashboardStatsDto Stats { get; set; } = new();
    public List<RankMemberCountDto> Rows { get; set; } = new();
}

public class RankDashboardStatsDto
{
    /// <summary>Miembros con historial de rango (su rango vigente).</summary>
    public int TotalMembers { get; set; }
    public int TotalRanks { get; set; }
    /// <summary>El rango activo mas alto que tiene al menos un miembro.</summary>
    public string? HighestRankName { get; set; }
    /// <summary>Miembros sin historial de rango.</summary>
    public int UnrankedCount { get; set; }
}

public class RankMemberCountDto
{
    public int RankId { get; set; }
    public string RankName { get; set; } = string.Empty;
    public string? RankCode { get; set; }
    public int MemberCount { get; set; }
    public decimal Percentage { get; set; }
}
