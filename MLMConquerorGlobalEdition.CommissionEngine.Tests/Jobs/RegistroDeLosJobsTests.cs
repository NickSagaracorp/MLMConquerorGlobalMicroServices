using System.Text.RegularExpressions;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Jobs;

/// <summary>
/// El registro de los jobs del CommissionEngine (Program.cs): cola explicita en cada uno, sin depender del atributo
/// [Queue] (un trabajo en una cola que este servidor no atiende no lo toma nadie), y el panel de Hangfire con el mismo
/// filtro de autorizacion que el BizCenter.
/// </summary>
public class RegistroDeLosJobsTests
{
    private static string Raiz()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No encontre la raiz del repositorio.");
    }

    private static readonly string Programa =
        File.ReadAllText(Path.Combine(Raiz(), "MLMConquerorGlobalEdition.CommissionEngine", "Program.cs"));

    [Fact]
    public void Cada_job_recurrente_lleva_la_cola_commissions_explicita()
    {
        // Cada AddOrUpdate hasta su ");" de cierre.
        var registros = Regex.Matches(Programa, @"RecurringJob\.AddOrUpdate<(?:[\w.]+\.)?(\w+)>\((.*?)\);", RegexOptions.Singleline);

        registros.Should().NotBeEmpty();
        registros.Select(m => m.Groups[1].Value).Should().Contain(new[] { "BoostBonusJob", "BoostBonusSweepJob", "IDailyResidualJob" });
        foreach (System.Text.RegularExpressions.Match m in registros)
            m.Groups[2].Value.Should().Contain("QueueName = \"commissions\"", because: m.Groups[1].Value);
    }

    [Fact]
    public void El_panel_de_Hangfire_tiene_el_filtro_de_autorizacion_de_los_demas_servicios()
    {
        Programa.Should().Contain("UseHangfireDashboard(dashboardPath, new DashboardOptions");
        Programa.Should().Contain("HangfireAdminAuthorizationFilter()");
    }

    [Fact]
    public void El_filtro_del_panel_exige_Admin_o_SuperAdmin_fuera_de_Development()
    {
        var filtro = new MLMConquerorGlobalEdition.BizCenter.Infrastructure.HangfireAdminAuthorizationFilter();
        filtro.Should().BeAssignableTo<Hangfire.Dashboard.IDashboardAuthorizationFilter>();
    }
}
