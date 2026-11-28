using MLMConquerorGlobalEdition.Domain.Entities.General;

namespace MLMConquerorGlobalEdition.Domain.Entities.Rank;

/// <summary>
/// Dias seguidos que un ambassador lleva calificando un rango que aun no logro para el Rank Achievement
/// Bonus. Solo existe mientras califica: el dia que no califica se borra y la cuenta vuelve a cero.
/// Dias seguidos = LastQualifiedDate - StreakStart + 1.
/// </summary>
public class MemberRankStreak : AuditChangesLongKey
{
    public string MemberId { get; set; } = string.Empty;
    public int RankDefinitionId { get; set; }
    public DateTime StreakStart { get; set; }
    public DateTime LastQualifiedDate { get; set; }
}
