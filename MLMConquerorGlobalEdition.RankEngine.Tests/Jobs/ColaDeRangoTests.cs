using Hangfire;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.RankEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Jobs;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Jobs;

/// <summary>
/// Los jobs recurrentes de rango (cola de cada 5 minutos y barrido nocturno): viven en Repository para que todos los
/// planificadores de Hangfire carguen su tipo, y el barrido marca como expiradas las entradas agotadas de mas de 48 h.
/// </summary>
public class ColaDeRangoTests
{
    private static readonly DateTime Ahora = new(2026, 11, 29, 3, 30, 0);

    [Theory]
    [InlineData(typeof(ProcessRankQueueJob))]
    [InlineData(typeof(RankEvaluationSweepJob))]
    public void Los_jobs_de_rango_viven_en_Repository_y_van_a_la_cola_rank(Type job)
    {
        job.Assembly.Should().BeSameAs(typeof(AppDbContext).Assembly,
            "el planificador de recurrentes corre en todos los servicios y todos referencian Repository");
        job.GetCustomAttributes(typeof(QueueAttribute), false).Cast<QueueAttribute>().Single().Queue.Should().Be("rank");
    }

    [Fact]
    public void La_interfaz_del_residual_nocturno_vive_en_Repository()
    {
        typeof(IDailyResidualJob).Assembly.Should().BeSameAs(typeof(AppDbContext).Assembly);
    }

    private static RankEvaluationQueue Entrada(string miembro, DateTime cuando, int intentos = 0, string? error = null) => new()
    {
        TriggerMemberId = miembro, EvaluateMemberId = miembro, TriggerEvent = RankEvaluationTrigger.Enrollment,
        TriggerDate = cuando, RetryCount = intentos, ErrorMessage = error, CreatedBy = "t", CreationDate = cuando
    };

    [Fact]
    public async Task La_cola_evalua_una_vez_a_cada_miembro_y_marca_sus_entradas()
    {
        await using var db = InMemoryDbHelper.Create();
        db.RankEvaluationQueue.AddRange(Entrada("A", Ahora.AddMinutes(-3)), Entrada("A", Ahora.AddMinutes(-2)), Entrada("B", Ahora));
        await db.SaveChangesAsync();
        var evaluador = new Mock<IEvaluadorDeRango>();
        evaluador.Setup(e => e.EvaluarAsync("A", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        evaluador.Setup(e => e.EvaluarAsync("B", It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("caido"));

        await new ProcessRankQueueJob(evaluador.Object, db, NullLogger<ProcessRankQueueJob>.Instance).ExecuteAsync();

        evaluador.Verify(e => e.EvaluarAsync("A", It.IsAny<CancellationToken>()), Times.Once);
        db.RankEvaluationQueue.Where(e => e.EvaluateMemberId == "A").Should().OnlyContain(e => e.IsProcessed);
        var b = db.RankEvaluationQueue.Single(e => e.EvaluateMemberId == "B");
        (b.IsProcessed, b.RetryCount, b.ErrorMessage).Should().Be((false, 1, "caido"));
    }

    [Fact]
    public async Task Las_agotadas_de_mas_de_48_horas_se_marcan_como_expiradas_y_las_demas_no()
    {
        await using var db = InMemoryDbHelper.Create();
        db.RankEvaluationQueue.AddRange(
            Entrada("VIEJA-AGOTADA", Ahora.AddHours(-49), intentos: 3, error: "timeout"),
            Entrada("VIEJA-SIN-AGOTAR", Ahora.AddHours(-49), intentos: 1),
            Entrada("RECIENTE-AGOTADA", Ahora.AddHours(-47), intentos: 3));
        await db.SaveChangesAsync();

        var marcadas = await RankEvaluationSweepJob.MarcarAgotadasVencidasAsync(db, Ahora, NullLogger.Instance);

        marcadas.Should().Be(1);
        var vieja = db.RankEvaluationQueue.Single(e => e.EvaluateMemberId == "VIEJA-AGOTADA");
        vieja.IsProcessed.Should().BeTrue();
        vieja.ProcessedAt.Should().Be(Ahora);
        vieja.ProcessedBy.Should().Be(RankEvaluationSweepJob.ProcessedByExpirada);
        vieja.ErrorMessage.Should().Be("EXPIRADA: timeout");
        db.RankEvaluationQueue.Where(e => e.EvaluateMemberId != "VIEJA-AGOTADA").Should().OnlyContain(e => !e.IsProcessed,
            "la que aun puede reintentarse la toma la cola, y la reciente la fase 1 del barrido");
    }

    [Fact]
    public async Task El_barrido_cierra_las_expiradas_y_evalua_a_los_ambassadors_activos()
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "AMB", FirstName = "A", LastName = "B", Country = "US",
            MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Active, CreatedBy = "t"
        });
        db.RankEvaluationQueue.Add(Entrada("OTRO", new DateTime(2026, 6, 1), intentos: 3, error: "x"));
        await db.SaveChangesAsync();
        var evaluador = new Mock<IEvaluadorDeRango>();

        await new RankEvaluationSweepJob(evaluador.Object, db, NullLogger<RankEvaluationSweepJob>.Instance).ExecuteAsync();

        db.RankEvaluationQueue.Single().IsProcessed.Should().BeTrue();
        evaluador.Verify(e => e.EvaluarAsync("AMB", It.IsAny<CancellationToken>()), Times.Once);
        evaluador.Verify(e => e.EvaluarAsync("OTRO", It.IsAny<CancellationToken>()), Times.Never);
    }
}
