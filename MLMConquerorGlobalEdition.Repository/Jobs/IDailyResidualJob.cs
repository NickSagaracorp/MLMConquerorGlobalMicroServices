namespace MLMConquerorGlobalEdition.Repository.Jobs;

/// <summary>
/// El trabajo nocturno del Daily Residual (residual, Matching y Rank Achievement del dia que cerro). Lo implementa
/// CommissionEngine (<c>DailyResidualJob</c>); el trabajo recurrente "daily-residual" se registra con ESTA interfaz.
/// </summary>
/// <remarks>
/// El planificador de recurrentes de Hangfire corre en el servidor de CADA servicio y debe cargar el tipo del trabajo para
/// programarlo. Registrado con la clase de CommissionEngine, los demas servicios no la resolvian (JobLoadException) y a los
/// 5 intentos quedaba envenenado (NextExecution vacio): no habia residual, ni Matching, ni Rank Achievement. Con la interfaz,
/// que vive en Repository, todos cargan el tipo; la ejecucion va a la cola "commissions", que solo escucha CommissionEngine,
/// donde el contenedor resuelve la implementacion. La cola va explicita en el registro: el atributo [Queue] de la clase no
/// se lee a traves de la interfaz.
/// </remarks>
public interface IDailyResidualJob
{
    Task ExecuteAsync(CancellationToken ct = default);
}
