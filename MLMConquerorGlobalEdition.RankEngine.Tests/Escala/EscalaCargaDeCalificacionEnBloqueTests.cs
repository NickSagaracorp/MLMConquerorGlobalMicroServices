using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.BizCenter.Tests.Binario;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using Xunit.Abstractions;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Escala;

/// <summary>
/// La carga en bloque de las fotos de calificacion que usa el residual diario, sobre el millon de la base
/// de escala: los mismos ambassadors que el residual evalua (activos con puntos). Solo lee. Solo con
/// MLM_ESCALA_SQLSERVER y Medicion.runsettings.
/// </summary>
[Trait("Categoria", "Medicion")]
public class EscalaCargaDeCalificacionEnBloqueTests
{
    private readonly ITestOutputHelper _salida;
    public EscalaCargaDeCalificacionEnBloqueTests(ITestOutputHelper salida) => _salida = salida;

    [EscalaFact]
    public async Task Cargar_las_fotos_de_todos_los_ambassadors_que_cobran_residual()
    {
        await using var db = EscalaDb.Db(600);
        var ids = await (
            from s in db.MemberStatistics.AsNoTracking()
            join m in db.MemberProfiles.AsNoTracking() on s.MemberId equals m.MemberId
            where m.MemberType == MemberType.Ambassador && m.Status == MemberAccountStatus.Active
               && (s.DualTeamPoints > 0 || s.EnrollmentPoints > 0)
            select s.MemberId).ToListAsync();

        var servicio = new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db));
        var reloj = Stopwatch.StartNew();
        var fotos = await servicio.GetQualificationInputsForManyAsync(ids);
        reloj.Stop();

        _salida.WriteLine($"{ids.Count:N0} ambassadors, {fotos.Count:N0} fotos en {reloj.Elapsed.TotalSeconds:N1} s " +
                          $"({reloj.Elapsed.TotalMilliseconds / Math.Max(1, ids.Count):N2} ms por miembro).");
        fotos.Should().HaveCount(ids.Count);
        reloj.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(10), "es un job diario, pero no puede comerse la noche");
    }
}
