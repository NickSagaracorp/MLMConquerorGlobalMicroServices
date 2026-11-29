using MLMConquerorGlobalEdition.BizCenter.Tests.Reportes;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// El candado de un calculo contra SQL Server (sp_getapplock de sesion): dos corridas del mismo bono a la vez no pueden
/// entrar las dos; al terminar la primera, entra la siguiente. No escribe datos (solo toma y suelta el candado).
/// </summary>
[Collection(SqlServerReportesCollection.Nombre)]
public class SqlServerCandadoDeCalculoTests
{
    [SqlServerFact]
    public async Task Una_segunda_corrida_del_mismo_bono_no_entra_hasta_que_termina_la_primera()
    {
        var bono = $"prueba-{Guid.NewGuid():N}";
        await using var db1 = SqlServerReportes.Db();
        await using var db2 = SqlServerReportes.Db();

        var primera = await CandadoDeCalculo.TomarAsync(db1, bono);
        primera.Should().NotBeNull();

        (await CandadoDeCalculo.TomarAsync(db2, bono)).Should().BeNull("la primera corrida sigue");
        await using (var otroBono = await CandadoDeCalculo.TomarAsync(db2, bono + "-otro"))
            otroBono.Should().NotBeNull("cada bono tiene su candado");

        await primera!.DisposeAsync();
        await using var segunda = await CandadoDeCalculo.TomarAsync(db2, bono);
        segunda.Should().NotBeNull("al terminar la primera, entra la siguiente");
    }
}
