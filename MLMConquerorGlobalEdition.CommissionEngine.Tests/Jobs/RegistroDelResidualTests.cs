using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Jobs;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Jobs;

/// <summary>
/// El recurrente "daily-residual" se registra con IDailyResidualJob (Repository): el planificador de Hangfire de cualquier
/// servicio carga su tipo; con la clase de CommissionEngine, los demas fallaban con JobLoadException y lo envenenaban.
/// </summary>
public class RegistroDelResidualTests
{
    [Fact]
    public void El_job_nocturno_implementa_la_interfaz_que_todos_los_planificadores_cargan()
    {
        typeof(IDailyResidualJob).IsAssignableFrom(typeof(DailyResidualJob)).Should().BeTrue();
        typeof(IDailyResidualJob).Assembly.Should().BeSameAs(typeof(AppDbContext).Assembly);
    }

    [Fact]
    public void El_registro_usa_la_interfaz_y_la_cola_commissions()
    {
        var program = File.ReadAllText(Path.Combine(RaizDelRepositorio(), "MLMConquerorGlobalEdition.CommissionEngine", "Program.cs"))
            .Replace("\r\n", "\n");
        program.Should().Contain(
            "RecurringJob.AddOrUpdate<MLMConquerorGlobalEdition.Repository.Jobs.IDailyResidualJob>(\n    \"daily-residual\",\n    \"commissions\",");
    }

    private static string RaizDelRepositorio()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No se encontro la raiz del repositorio.");
    }
}
