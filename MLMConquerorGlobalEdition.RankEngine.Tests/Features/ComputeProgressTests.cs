using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.RankEngine.Features.GetRankProgress;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Features;

/// <summary>
/// El avance de la barra de progreso sale de la misma evaluacion que el motor (RankQualificationService.Evaluate):
/// topes por pierna y por rama, PersonalPoints y la puerta universal. 100 % si y solo si califica.
/// </summary>
public class ComputeProgressTests
{
    private static RankRequirement Req(int personalPoints = 0, int teamPoints = 0, double topeDt = 0,
        int enrollmentTeam = 0, double topeEt = 0, int externalMembers = 0, decimal salesVolume = 0) => new()
    {
        PersonalPoints = personalPoints, TeamPoints = teamPoints, MaxTeamPointsPerBranch = topeDt,
        EnrollmentTeam = enrollmentTeam, MaxEnrollmentTeamPointsPerBranch = topeEt,
        ExternalMembers = externalMembers, SalesVolume = salesVolume, CreatedBy = "t"
    };

    private static RankQualificationInputs Foto(bool puerta = true, int pcp = 12, int patrocinados = 3,
        int izq = 0, int der = 0, int[]? ramas = null, int personales = 0, int externos = 0, decimal ventas = 0) => new(
        puerta, pcp, patrocinados, 3, 9, 12, izq, der,
        (ramas ?? Array.Empty<int>()).Select((p, i) => new EnrollmentBranchPoints($"R{i}", p)).ToList(),
        personales, externos, ventas);

    [Fact]
    public void El_Dual_Team_cuenta_cada_pierna_hasta_su_tope_y_no_la_pierna_menor_por_dos()
    {
        // Titanium: 350 con tope 0,5 (175 por pierna). Piernas 300/100: 175 + 100 = 275 → 78,57 %.
        var p = GetRankProgressHandler.ComputeProgress(Foto(izq: 300, der: 100, personales: 1),
            Req(personalPoints: 1, teamPoints: 350, topeDt: 0.5));

        p.TeamPointsPercent.Should().Be(78.57);
        p.Qualifies.Should().BeFalse();
        p.OverallPercent.Should().BeLessThan(100);
    }

    [Fact]
    public void El_Enrollment_Team_cuenta_cada_rama_hasta_su_tope()
    {
        // Silver: 18 con tope 0,66 (12 por rama). Una sola rama de 30 → 12 → 66,67 %.
        var p = GetRankProgressHandler.ComputeProgress(Foto(ramas: new[] { 30 }, personales: 1),
            Req(personalPoints: 1, enrollmentTeam: 18, topeEt: 0.66));

        p.EnrollmentTeamPercent.Should().Be(66.67);
        p.Qualifies.Should().BeFalse();
    }

    [Fact]
    public void Con_todo_cumplido_califica_y_marca_cien()
    {
        var p = GetRankProgressHandler.ComputeProgress(Foto(ramas: new[] { 10, 10 }, personales: 1),
            Req(personalPoints: 1, enrollmentTeam: 18, topeEt: 0.66));

        p.Qualifies.Should().BeTrue();
        p.OverallPercent.Should().Be(100);
        p.GatePercent.Should().Be(100);
    }

    [Fact]
    public void Sin_la_puerta_universal_no_llega_a_cien_aunque_cumpla_los_ejes()
    {
        // PCP 6 con 1 patrocinado: camino con patrocinados min(33,3 %, 66,7 %) = 33,3; sin patrocinados 6/12 = 50.
        var p = GetRankProgressHandler.ComputeProgress(Foto(puerta: false, pcp: 6, patrocinados: 1, ramas: new[] { 10, 10 }, personales: 1),
            Req(personalPoints: 1, enrollmentTeam: 18, topeEt: 0.66));

        p.EnrollmentTeamPercent.Should().Be(100);
        p.GatePercent.Should().Be(50);
        p.Qualifies.Should().BeFalse();
        p.OverallPercent.Should().BeLessThan(100);
    }

    [Fact]
    public void Los_puntos_personales_son_los_de_las_estadisticas()
    {
        var p = GetRankProgressHandler.ComputeProgress(Foto(personales: 0), Req(personalPoints: 1));

        p.PersonalPointsPercent.Should().Be(0);
        p.Qualifies.Should().BeFalse();
    }

    [Fact]
    public void Un_eje_con_umbral_cero_no_cuenta()
    {
        var p = GetRankProgressHandler.ComputeProgress(Foto(), Req());

        p.TeamPointsPercent.Should().Be(100);
        p.Qualifies.Should().BeTrue();
        p.OverallPercent.Should().Be(100);
    }
}
