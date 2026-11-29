using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.SharedAPICenter.Services;

/// <summary>
/// System clock wrapper. Inject IDateTimeProvider instead of using
/// DateTime.Now or DateTime.UtcNow directly — enables deterministic unit testing.
/// </summary>
public class DateTimeProvider : IDateTimeProvider
{
    /// <summary>Hora de Nueva York (HoraNuevaYork), sin depender de la zona del servidor.</summary>
    public DateTime Now => MLMConquerorGlobalEdition.SharedKernel.HoraNuevaYork.Ahora;

    public DateTime UtcNow => DateTime.UtcNow;
}
