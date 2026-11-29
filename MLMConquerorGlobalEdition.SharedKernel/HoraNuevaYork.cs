namespace MLMConquerorGlobalEdition.SharedKernel;

/// <summary>
/// La hora del negocio: Nueva York (America/New_York, con horario de verano). Es la UNICA fuente de la
/// hora de negocio del sistema; todas las implementaciones de IDateTimeProvider.Now salen de aqui y los
/// procesos recurrentes de Hangfire se registran con <see cref="Zona"/>.
///
/// No depende de la zona horaria del servidor ni del contenedor: se parte siempre de
/// <see cref="DateTime.UtcNow"/> y se convierte. Un contenedor en UTC y un portatil en Bogota dan la
/// misma hora. Los valores que devuelve son <see cref="DateTimeKind.Unspecified"/> (hora de pared de
/// Nueva York): asi se persisten y se comparan con lo que ya hay en la base. No se les llama
/// <c>ToUniversalTime()</c> ni <c>ToLocalTime()</c>: eso los interpretaria con la zona del servidor; para
/// pasar a UTC esta <see cref="AUtc"/>.
///
/// UTC real (DateTime.UtcNow / IDateTimeProvider.UtcNow) queda solo para lo que cruza un protocolo:
/// tiempos de un JWT, firmas y cabeceras de terceros, cookies, caducidades de caches y duraciones.
/// </summary>
public static class HoraNuevaYork
{
    /// <summary>
    /// Zona de Nueva York. IANA en Linux/macOS (y Windows con ICU); si no, su equivalente de Windows; y si el sistema
    /// no trae datos de zonas (contenedor sin tzdata, WebAssembly en modo invariante), una zona propia con la regla de
    /// EE. UU. vigente desde 2007 (UTC-5, verano UTC-4 del segundo domingo de marzo al primer domingo de noviembre a
    /// las 2:00). Nunca falla al cargar.
    /// </summary>
    public static TimeZoneInfo Zona { get; } = ResolverZona();

    /// <summary>Ahora mismo, en hora de Nueva York.</summary>
    public static DateTime Ahora => DesdeUtc(DateTime.UtcNow);

    /// <summary>El dia de hoy en Nueva York (medianoche, sin hora).</summary>
    public static DateTime Hoy => Ahora.Date;

    /// <summary>Convierte un instante UTC a hora de Nueva York. Un valor sin tipo se toma como UTC.</summary>
    public static DateTime DesdeUtc(DateTime utc)
    {
        var u = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(u, Zona), DateTimeKind.Unspecified);
    }

    /// <summary>Convierte una hora de pared de Nueva York a UTC (para protocolos que la piden en UTC).</summary>
    public static DateTime AUtc(DateTime horaNuevaYork)
        => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(horaNuevaYork, DateTimeKind.Unspecified), Zona);

    private static TimeZoneInfo ResolverZona()
    {
        foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return ZonaPropia();
    }

    /// <summary>La regla de EE. UU. desde 2007, por si el sistema no trae datos de zonas.</summary>
    public static TimeZoneInfo ZonaPropia()
    {
        var inicio = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var fin    = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var regla  = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2007, 1, 1), DateTime.MaxValue.Date, TimeSpan.FromHours(1), inicio, fin);
        return TimeZoneInfo.CreateCustomTimeZone(
            "America/New_York", TimeSpan.FromHours(-5), "(UTC-05:00) Eastern Time (US & Canada)",
            "Eastern Standard Time", "Eastern Daylight Time", new[] { regla });
    }
}
