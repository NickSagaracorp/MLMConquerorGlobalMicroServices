using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

public class DateTimeProvider : IDateTimeProvider
{
    /// <summary>Hora de Nueva York (HoraNuevaYork), sin depender de la zona del servidor.</summary>
    public DateTime Now => MLMConquerorGlobalEdition.SharedKernel.HoraNuevaYork.Ahora;

    public DateTime UtcNow => DateTime.UtcNow;
}
