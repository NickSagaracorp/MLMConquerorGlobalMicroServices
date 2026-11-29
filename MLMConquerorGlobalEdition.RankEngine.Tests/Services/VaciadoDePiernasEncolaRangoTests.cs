using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.RankEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Services;

/// <summary>
/// El vaciado de piernas del binario encola la evaluacion de rango de quien cruza el umbral de Dual Team de algun rango
/// (solo los cruces, sin duplicar una pendiente): antes solo lo veia el barrido de las 03:30.
/// </summary>
public class VaciadoDePiernasEncolaRangoTests
{
    private static RankRequirement Req(int tp, double tope) => new() { TeamPoints = tp, MaxTeamPointsPerBranch = tope, CreatedBy = "t" };

    [Theory]
    [InlineData(40, 60, 50, 60, true)]    // 40+50 = 90 → 50+50 = 100: cruza
    [InlineData(50, 60, 60, 60, false)]   // ya cumplia
    [InlineData(10, 300, 40, 300, false)] // la pierna fuerte se recorta a 50: 40+50 = 90, no llega
    [InlineData(40, 60, 30, 60, false)]   // bajar no cruza hacia arriba
    public void El_cruce_usa_el_tope_por_pierna(int viejaIzq, int viejaDer, int nuevaIzq, int nuevaDer, bool cruza)
    {
        RankCaps.CrossesDualTeamThreshold(new[] { Req(100, 0.5) }, viejaIzq, viejaDer, nuevaIzq, nuevaDer).Should().Be(cruza);
    }

    private static async Task<AppDbContext> EscenarioAsync(decimal izquierda)
    {
        var db = InMemoryDbHelper.Create();
        db.RankDefinitions.Add(new RankDefinition
        {
            Id = 4, Name = "Titanium", SortOrder = 4, Status = RankDefinitionStatus.Active, CreatedBy = "t",
            Requirements = new List<RankRequirement> { new() { LevelNo = 1, TeamPoints = 100, MaxTeamPointsPerBranch = 0.5, CreatedBy = "t" } }
        });
        db.DualTeamTree.Add(new DualTeamEntity { MemberId = "P", LeftLegPoints = izquierda, RightLegPoints = 60, CreatedBy = "t" });
        db.DualLegDeltas.Add(new DualLegDelta { StartMemberId = "P", Side = TreeSide.Left, Points = 10, NodeCount = 1, CreatedBy = "t" });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Quien_cruza_el_umbral_al_vaciar_queda_en_la_cola_de_rango()
    {
        await using var db = await EscenarioAsync(izquierda: 40);

        await LegPointMaintenance.DrainAsync(db);

        var e = db.RankEvaluationQueue.Single();
        (e.EvaluateMemberId, e.TriggerEvent, e.IsProcessed).Should().Be(("P", RankEvaluationTrigger.LegPoints, false));
    }

    [Fact]
    public async Task Sin_cruce_no_se_encola()
    {
        await using var db = await EscenarioAsync(izquierda: 50);

        await LegPointMaintenance.DrainAsync(db);

        db.RankEvaluationQueue.Should().BeEmpty();
    }

    [Fact]
    public async Task No_duplica_una_entrada_pendiente()
    {
        await using var db = await EscenarioAsync(izquierda: 40);
        db.RankEvaluationQueue.Add(new RankEvaluationQueue
        {
            TriggerMemberId = "X", EvaluateMemberId = "P", TriggerEvent = RankEvaluationTrigger.Enrollment, CreatedBy = "t"
        });
        await db.SaveChangesAsync();

        await LegPointMaintenance.DrainAsync(db);

        db.RankEvaluationQueue.Should().ContainSingle();
    }
}
