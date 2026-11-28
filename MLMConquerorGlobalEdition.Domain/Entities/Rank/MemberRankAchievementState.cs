using MLMConquerorGlobalEdition.Domain.Entities.General;

namespace MLMConquerorGlobalEdition.Domain.Entities.Rank;

/// <summary>
/// El rango mas alto por el que el ambassador ya tiene su Rank Achievement Bonus (o que ya tenia al
/// encender el bono: la migracion lo siembra con su rango de por vida, para no pagar de golpe rangos
/// logrados antes). Solo se paga lo que esta por encima.
/// </summary>
public class MemberRankAchievementState : AuditChangesLongKey
{
    public string MemberId { get; set; } = string.Empty;

    /// <summary>SortOrder del rango mas alto ya logrado para el bono (0 = ninguno).</summary>
    public int HighestAwardedSortOrder { get; set; }

    /// <summary>true si el valor vino de la siembra inicial, no de un bono pagado.</summary>
    public bool IsBaseline { get; set; }

    public DateTime LastUpdateDate { get; set; }
}
