namespace MLMConquerorGlobalEdition.Domain.Constants;

/// <summary>
/// Rank Achievement Bonus (plan p. 12, 14 y 16): pago unico al lograr un rango, cuando el ambassador lo
/// califica los dias seguidos que pide su periodo de calificacion (<c>RankRequirement.LifetimeHoldingDuration</c>).
/// El monto es <c>RankRequirement.RankBonus</c>. Un tipo de comision por rango:
/// FirstTypeId + (SortOrder - 1), con LifeTimeRank = SortOrder.
/// </summary>
public static class RankAchievementBonus
{
    /// <summary>Categoria propia; la 9 es la antiguedad de rango.</summary>
    public const int CategoryId = 10;

    /// <summary>Despues de la antiguedad de rango (86 a 104).</summary>
    public const int FirstTypeId = 105;

    /// <summary>Rangos Diamond (SortOrder 10 a 14): dos cuotas, el dia 10 de cada mes (plan p. 16).</summary>
    public const int FirstDiamondSortOrder = 10;

    /// <summary>Rangos Royal (SortOrder 15 a 19): cuatro cuotas, el dia 10 de cada mes (plan p. 16).</summary>
    public const int FirstRoyalSortOrder = 15;
}
