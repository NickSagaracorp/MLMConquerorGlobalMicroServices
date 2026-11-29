namespace MLMConquerorGlobalEdition.Domain.Constants;

/// <summary>
/// Car Bonus: las reglas que comparten el calculo (CommissionEngine) y las pantallas del BizCenter y del admin
/// (CommissionsService). Antes estaban copiadas en los dos sitios y, si se cambiaba una sola, la pantalla y el pago
/// dejaban de coincidir.
/// </summary>
public static class CarBonus
{
    /// <summary>CommissionTypes.Id del Car Bonus.</summary>
    public const int TypeId = 85;

    /// <summary>"Leadership Bonuses": el calculo exige el tipo en esta categoria.</summary>
    public const int CategoryId = 4;

    /// <summary>Monto si el tipo no tiene Amount.</summary>
    public const decimal DefaultAmount = 500m;

    /// <summary>Puntos por defecto si el tipo no existe (solo las pantallas los usan).</summary>
    public const int DefaultTeamPoints = 1000;
    public const int DefaultPersonalPoints = 6;

    /// <summary>
    /// Puntos de una suscripcion activa segun su nivel (plan de compensacion): VIP (2) 1, Elite (3) 6, Turbo (4) 6;
    /// cualquier otro nivel (Lifestyle Ambassador, 1) 0.
    /// </summary>
    public static int PuntosDelNivel(int membershipLevelId) => membershipLevelId switch
    {
        2 => 1,
        3 => 6,
        4 => 6,
        _ => 0
    };

    /// <summary>Embajador para el Car: tiene una suscripcion Elite (3) o Turbo (4) activa al cierre del mes.</summary>
    public static bool EsEmbajador(int membershipLevelId) => membershipLevelId is 3 or 4;
}
