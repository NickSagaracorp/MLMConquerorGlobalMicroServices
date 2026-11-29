using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Jobs;

/// <summary>
/// ErrorHandlingBehavior convierte las excepciones en INTERNAL_ERROR: si el job solo lo escribia en el log, Hangfire lo
/// daba por bueno (sin reintento ni rastro). Ahora un error real hace fallar el job; lo esperado (ya calculado, bono
/// apagado con IsActive, otra corrida en curso en los mensuales) no.
/// </summary>
public class JobsQueFallanTests
{
    private static readonly Result<CalculationResultResponse> Ok = Result<CalculationResultResponse>.Success(new CalculationResultResponse());
    private static Result<CalculationResultResponse> Falla(string codigo) => Result<CalculationResultResponse>.Failure(codigo, "x");

    private static Mock<IDateTimeProvider> Reloj(DateTime ahora)
    {
        var r = new Mock<IDateTimeProvider>();
        r.Setup(x => x.Now).Returns(ahora);
        return r;
    }

    private static Mock<IMediator> Mediador(Result<CalculationResultResponse> residual, Result<CalculationResultResponse>? matching = null,
        Result<CalculationResultResponse>? logros = null)
    {
        var m = new Mock<IMediator>();
        m.Setup(x => x.Send(It.IsAny<CalculateDailyResidualCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(residual);
        m.Setup(x => x.Send(It.IsAny<CalculateMatchingBonusCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(matching ?? Ok);
        m.Setup(x => x.Send(It.IsAny<EvaluateRankAchievementsCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(logros ?? Ok);
        return m;
    }

    private static DailyResidualJob Residual(Mock<IMediator> m) =>
        new(m.Object, NullLogger<DailyResidualJob>.Instance, Reloj(new DateTime(2026, 12, 1, 0, 30, 0)).Object);

    [Fact]
    public async Task El_residual_con_un_error_real_falla_el_job_y_no_corre_el_Matching_ni_el_Rank_Achievement()
    {
        var m = Mediador(Falla("INTERNAL_ERROR"));

        var act = () => Residual(m).ExecuteAsync();

        (await act.Should().ThrowAsync<CalculoFallidoException>()).Which.Codigo.Should().Be("INTERNAL_ERROR");
        m.Verify(x => x.Send(It.IsAny<CalculateMatchingBonusCommand>(), It.IsAny<CancellationToken>()), Times.Never);
        m.Verify(x => x.Send(It.IsAny<EvaluateRankAchievementsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Otra_corrida_del_residual_en_curso_falla_el_job_para_que_Hangfire_lo_reintente()
    {
        var act = () => Residual(Mediador(Falla("CALCULATION_IN_PROGRESS"))).ExecuteAsync();

        await act.Should().ThrowAsync<CalculoFallidoException>();
    }

    [Fact]
    public async Task El_dia_ya_calculado_no_es_un_error_y_sigue_con_el_Matching_y_el_Rank_Achievement()
    {
        var m = Mediador(Falla("ALREADY_CALCULATED"), Falla("ALREADY_CALCULATED"));

        await Residual(m).ExecuteAsync();

        m.Verify(x => x.Send(It.IsAny<CalculateMatchingBonusCommand>(), It.IsAny<CancellationToken>()), Times.Once);
        m.Verify(x => x.Send(It.IsAny<EvaluateRankAchievementsCommand>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Un_error_del_Matching_falla_el_job_despues_de_correr_el_Rank_Achievement()
    {
        var m = Mediador(Ok, Falla("INTERNAL_ERROR"));

        var act = () => Residual(m).ExecuteAsync();

        (await act.Should().ThrowAsync<CalculoFallidoException>()).Which.Calculo.Should().Be("MatchingBonus");
        m.Verify(x => x.Send(It.IsAny<EvaluateRankAchievementsCommand>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("INTERNAL_ERROR", true)]
    [InlineData("ALREADY_CALCULATED", false)]
    [InlineData("NO_PRESIDENTIAL_TYPES", false)]   // apagado con IsActive
    [InlineData("CALCULATION_IN_PROGRESS", false)] // otra corrida lo esta calculando
    public async Task Presidential_lanza_solo_con_un_error_real(string codigo, bool lanza)
    {
        var m = new Mock<IMediator>();
        m.Setup(x => x.Send(It.IsAny<CalculatePresidentialBonusCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(Falla(codigo));
        var job = new PresidentialBonusJob(m.Object, NullLogger<PresidentialBonusJob>.Instance, Reloj(new DateTime(2026, 4, 1, 1, 0, 0)).Object);

        var act = () => job.ExecuteAsync();

        if (lanza) await act.Should().ThrowAsync<CalculoFallidoException>();
        else await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData("INTERNAL_ERROR", true)]
    [InlineData("ALREADY_CALCULATED", false)]
    [InlineData("NO_CAR_BONUS_TYPE", false)]
    [InlineData("CALCULATION_IN_PROGRESS", false)]
    public async Task Car_y_su_barrido_lanzan_solo_con_un_error_real(string codigo, bool lanza)
    {
        var m = new Mock<IMediator>();
        m.Setup(x => x.Send(It.IsAny<CalculateCarBonusCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(Falla(codigo));
        var reloj = Reloj(new DateTime(2026, 4, 1, 1, 30, 0)).Object;

        Func<Task> job = () => new CarBonusJob(m.Object, NullLogger<CarBonusJob>.Instance, reloj).ExecuteAsync();
        Func<Task> barrido = () => new CarBonusSweepJob(m.Object, reloj, NullLogger<CarBonusSweepJob>.Instance).ExecuteAsync();

        foreach (var act in new[] { job, barrido })
            if (lanza) await act.Should().ThrowAsync<CalculoFallidoException>();
            else await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData("INTERNAL_ERROR", true)]
    [InlineData("ALREADY_CALCULATED", false)]
    [InlineData("NO_BOOST_TYPES", false)]
    public async Task Boost_y_su_barrido_lanzan_solo_con_un_error_real(string codigo, bool lanza)
    {
        var m = new Mock<IMediator>();
        m.Setup(x => x.Send(It.IsAny<CalculateBoostBonusCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(Falla(codigo));
        var reloj = Reloj(new DateTime(2026, 3, 30, 2, 0, 0)).Object;

        Func<Task> job = () => new BoostBonusJob(m.Object, NullLogger<BoostBonusJob>.Instance, reloj).ExecuteAsync();
        Func<Task> barrido = () => new BoostBonusSweepJob(m.Object, reloj, NullLogger<BoostBonusSweepJob>.Instance).ExecuteAsync();

        foreach (var act in new[] { job, barrido })
            if (lanza) await act.Should().ThrowAsync<Exception>();
            else await act.Should().NotThrowAsync();
        // El barrido intenta las cuatro semanas aunque una falle.
        m.Verify(x => x.Send(It.IsAny<CalculateBoostBonusCommand>(), It.IsAny<CancellationToken>()), Times.Exactly(5));
    }

    // ── Consolidacion semanal: con que tipo se acredita ─────────────────────────────────────────────────────────────

    private static CommissionType Tipo(int id, bool activo, int rango, int sobre = 0) => new()
    {
        Id = id, Name = $"T{id}", CommissionCategoryId = 3, IsActive = activo, ResidualBased = true,
        CurrentRank = rango, ResidualOverCommissionType = sobre, CreatedBy = "seed"
    };

    [Fact]
    public async Task La_consolidacion_acredita_en_el_DTR_del_rango_mas_bajo_aunque_el_residual_este_apagado_y_nunca_en_un_Matching()
    {
        await using var db = InMemoryDbHelper.Create();
        // 3: Matching (Id mas bajo, antes ganaba); 9: Gold; 8: Silver apagado. Gana el 8.
        db.CommissionTypes.AddRange(Tipo(3, activo: true, rango: 0, sobre: 8), Tipo(9, activo: true, rango: 2), Tipo(8, activo: false, rango: 1));
        db.DailyResidualEarnings.Add(new DailyResidualEarning
        {
            BeneficiaryMemberId = "A", Amount = 150m, EarnedDate = new DateTime(2026, 3, 1), Status = CommissionEarningStatus.Pending,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();

        await new DailyResidualConsolidationJob(db, Reloj(new DateTime(2026, 3, 2, 3, 0, 0)).Object,
            NullLogger<DailyResidualConsolidationJob>.Instance).ExecuteAsync();

        db.CommissionEarnings.Single().CommissionTypeId.Should().Be(8);
    }

    [Fact]
    public async Task Sin_ningun_DTR_la_consolidacion_falla_con_un_mensaje_claro_en_vez_de_acreditar_en_el_Id_1()
    {
        await using var db = InMemoryDbHelper.Create();
        db.DailyResidualEarnings.Add(new DailyResidualEarning
        {
            BeneficiaryMemberId = "A", Amount = 150m, EarnedDate = new DateTime(2026, 3, 1), Status = CommissionEarningStatus.Pending,
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();

        var act = () => new DailyResidualConsolidationJob(db, Reloj(new DateTime(2026, 3, 2, 3, 0, 0)).Object,
            NullLogger<DailyResidualConsolidationJob>.Instance).ExecuteAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*daily residual commission type*");
        db.CommissionEarnings.Should().BeEmpty();
        db.DailyResidualEarnings.Single().Status.Should().Be(CommissionEarningStatus.Pending);
    }
}
