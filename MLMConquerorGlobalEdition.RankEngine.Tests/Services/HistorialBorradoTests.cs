using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.RankEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Services;

/// <summary>
/// Las filas borradas logicamente no cuentan en ningun sitio, igual que en EvaluateRankHandler: ni el historial de
/// rangos (pantallas y reportes) ni los nodos de los arboles (ramas y piernas de la calificacion).
/// </summary>
public class HistorialBorradoTests
{
    private static readonly DateTime Dia = new(2026, 11, 1);

    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.RankDefinitions.AddRange(
            new RankDefinition { Id = 1, Name = "Silver", SortOrder = 1, Status = RankDefinitionStatus.Active, CreatedBy = "t" },
            new RankDefinition { Id = 5, Name = "Jade", SortOrder = 5, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
        db.MemberRankHistories.AddRange(
            new MemberRankHistory { MemberId = "A", RankDefinitionId = 1, AchievedAt = Dia, CreatedBy = "t" },
            new MemberRankHistory { MemberId = "A", RankDefinitionId = 5, AchievedAt = Dia.AddDays(1), IsDeleted = true, CreatedBy = "t" });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task El_rango_vigente_y_el_de_por_vida_ignoran_las_filas_borradas()
    {
        await using var db = await EscenarioAsync();

        (await db.GetCurrentRankAsync("A"))!.RankDefinitionId.Should().Be(1);
        (await db.GetLifetimeRanksAsync(new[] { "A" }))["A"].RankDefinitionId.Should().Be(1);
        db.LifetimeRankSinceRows().Single().RankDefinitionId.Should().Be(1);
        db.CurrentRankRows().Single().RankDefinitionId.Should().Be(1);
    }

    [Fact]
    public async Task El_resumen_de_rango_de_las_pantallas_ignora_las_filas_borradas()
    {
        await using var db = await EscenarioAsync();
        var servicio = new RankComputationService(db,
            new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db)));

        var resumen = await servicio.GetSummaryAsync("A");

        resumen.LifetimeRankId.Should().Be(1);
    }

    [Fact]
    public async Task Las_ramas_borradas_no_cuentan_para_el_Enrollment_Team()
    {
        await using var db = InMemoryDbHelper.Create();
        db.GenealogyTree.AddRange(
            new GenealogyEntity { MemberId = "B", ParentMemberId = "A", HierarchyPath = "/A/B/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "C", ParentMemberId = "A", HierarchyPath = "/A/C/", Level = 1, IsDeleted = true, CreatedBy = "t" });
        await db.SaveChangesAsync();

        var ramas = await new EnrollmentTeamPointsService(db).GetEnrollmentBranchPointsAsync("A");

        ramas.Select(r => r.ChildMemberId).Should().Equal("B");
    }
}
