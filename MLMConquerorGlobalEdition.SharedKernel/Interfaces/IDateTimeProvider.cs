namespace MLMConquerorGlobalEdition.SharedKernel.Interfaces;

/// <summary>
/// Fuente única de la hora, inyectable para poder fijarla en pruebas.
///
/// La convención del sistema es <b>hora de Nueva York</b> (America/New_York, con horario de verano),
/// sin depender de la zona horaria del servidor ni del contenedor: <see cref="Now"/> sale de
/// <see cref="HoraNuevaYork.Ahora"/> y es lo que usa toda la lógica de negocio —comisiones, rangos,
/// facturación, auditoría— y lo que se persiste en la base de datos. Los procesos recurrentes de
/// Hangfire se registran con <see cref="HoraNuevaYork.Zona"/>, así "el día", "la semana" y "el mes"
/// son siempre los de Nueva York.
///
/// <see cref="UtcNow"/> existe para los pocos sitios donde el formato lo exige y no es
/// negociable: los tiempos de un JWT (<c>nbf</c>, <c>exp</c>, <c>iat</c>) son epoch UTC por
/// especificación, y cualquier comparación contra ellos tiene que hacerse en UTC. Meter
/// hora local en un JWT lo sella con el desfase del huso: con UTC−5, un token de
/// cinco minutos nace expirado hace casi cinco horas. Igual con firmas y cabeceras de terceros.
///
/// Regla práctica: si el valor se guarda en nuestra base o se compara con otro valor
/// nuestro, usa <see cref="Now"/>. Si cruza un límite de protocolo, usa <see cref="UtcNow"/>.
/// Donde no hay inyección, <see cref="HoraNuevaYork.Ahora"/> da lo mismo que <see cref="Now"/>.
/// </summary>
public interface IDateTimeProvider
{
    /// <summary>Hora de Nueva York. El valor por defecto para lógica de negocio y persistencia.</summary>
    DateTime Now { get; }

    /// <summary>Hora UTC. Solo para formatos que la exigen, como los tiempos de un JWT.</summary>
    DateTime UtcNow { get; }
}
