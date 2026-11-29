using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Un periodo del Boost o del Car que ya se calculo sin pagar a nadie queda marcado y el barrido no lo
/// vuelve a calcular; uno que todavia no termina no se marca.
/// </summary>
public class PeriodoCalculadoTests
{
    private static readonly DateTime Ahora = new(2026, 3, 25, 12, 0, 0); // miercoles
    private static readonly DateTime LunesPasado = new(2026, 3, 16);
    private static readonly DateTime EsteLunes = new(2026, 3, 23);

    private static (Mock<IDateTimeProvider>, Mock<ICurrentUserService>) Contexto(DateTime? ahora = null)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(ahora ?? Ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("system");
        return (reloj, usuario);
    }

    private static CalculateBoostBonusHandler Boost(Repository.Context.AppDbContext db)
    {
        var (reloj, usuario) = Contexto();
        return new CalculateBoostBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static CalculateCarBonusHandler Car(Repository.Context.AppDbContext db)
    {
        var (reloj, usuario) = Contexto();
        return new CalculateCarBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static CommissionType TipoBoost() => new()
    {
        Id = 50, CommissionCategoryId = 5, Name = "Boost Gold", IsActive = true, TriggerOrder = 1,
        NewMembers = 6, Amount = 600m, LifeTimeRank = 3, MaxEnrollmentTeamPointsPerBranch = 0.5,
        CreatedBy = "seed", CreationDate = Ahora
    };

    private static CommissionType TipoCar(int equipo) => new()
    {
        Id = 85, CommissionCategoryId = 4, Name = "Car Bonus", IsActive = true,
        PersonalPoints = 6, TeamPoints = equipo, Amount = 500m, CreatedBy = "seed", CreationDate = Ahora
    };

    [Fact]
    public async Task Boost_una_semana_pasada_sin_pagos_queda_marcada_y_no_se_recalcula()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoBoost());
        await db.SaveChangesAsync();

        var primera = await Boost(db).Handle(new CalculateBoostBonusCommand(LunesPasado), CancellationToken.None);
        var segunda = await Boost(db).Handle(new CalculateBoostBonusCommand(LunesPasado), CancellationToken.None);

        primera.IsSuccess.Should().BeTrue();
        primera.Value!.RecordsCreated.Should().Be(0);
        segunda.ErrorCode.Should().Be("ALREADY_CALCULATED");
        var marca = await db.CommissionPeriodRuns.SingleAsync();
        marca.Bonus.Should().Be(CommissionPeriodRun.Boost);
        marca.PeriodStart.Should().Be(LunesPasado);
    }

    [Fact]
    public async Task Boost_la_semana_en_curso_no_se_marca()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoBoost());
        await db.SaveChangesAsync();

        var primera = await Boost(db).Handle(new CalculateBoostBonusCommand(EsteLunes), CancellationToken.None);
        var otraVez = await Boost(db).Handle(new CalculateBoostBonusCommand(EsteLunes), CancellationToken.None);

        // La semana en curso todavia puede tener altas: se rechaza (no se calcula ni se marca) y se puede pedir
        // de nuevo cuando cierre.
        primera.ErrorCode.Should().Be("WEEK_NOT_CLOSED");
        otraVez.ErrorCode.Should().Be("WEEK_NOT_CLOSED");
        (await db.CommissionPeriodRuns.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Car_un_mes_pasado_sin_ganadores_queda_marcado_y_no_se_recalcula()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoCar(equipo: 100));
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = "A", MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            StartDate = Ahora.AddMonths(-3), CreatedBy = "seed", CreationDate = Ahora.AddMonths(-3)
        });
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = "A", HierarchyPath = "/A/", Level = 1, Node = HierarchyId.Parse("/1/"), CreatedBy = "seed"
        });
        await db.SaveChangesAsync();

        var febrero = new DateTime(2026, 2, 1);
        var primera = await Car(db).Handle(new CalculateCarBonusCommand(febrero), CancellationToken.None);
        var segunda = await Car(db).Handle(new CalculateCarBonusCommand(febrero), CancellationToken.None);

        primera.IsSuccess.Should().BeTrue();
        primera.Value!.RecordsCreated.Should().Be(0);
        segunda.ErrorCode.Should().Be("ALREADY_CALCULATED");
        (await db.CommissionPeriodRuns.SingleAsync()).PeriodStart.Should().Be(febrero);

        // El mes en curso no se marca.
        await Car(db).Handle(new CalculateCarBonusCommand(new DateTime(2026, 3, 1)), CancellationToken.None);
        (await db.CommissionPeriodRuns.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task El_job_del_domingo_calcula_la_ultima_semana_completa_no_la_que_va_en_curso()
    {
        DateTime? semana = null;
        var mediator = new Mock<IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<CalculateBoostBonusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>(
                (req, _) => semana = ((CalculateBoostBonusCommand)req).PeriodDate)
            .ReturnsAsync(Result<CalculationResultResponse>.Success(new CalculationResultResponse()));
        var (reloj, _) = Contexto(new DateTime(2026, 3, 29, 3, 0, 0)); // domingo 3 AM

        await new BoostBonusJob(mediator.Object, Mock.Of<ILogger<BoostBonusJob>>(), reloj.Object)
            .ExecuteAsync(CancellationToken.None);

        semana.Should().Be(LunesPasado, "la semana del 23 al 29 todavia no termina");
    }

    [Fact]
    public async Task El_job_del_lunes_02_00_NY_calcula_la_semana_que_cerro_ayer()
    {
        DateTime? semana = null;
        var mediator = new Mock<IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<CalculateBoostBonusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>(
                (req, _) => semana = ((CalculateBoostBonusCommand)req).PeriodDate)
            .ReturnsAsync(Result<CalculationResultResponse>.Success(new CalculationResultResponse()));
        var (reloj, _) = Contexto(new DateTime(2026, 3, 30, 2, 0, 0)); // lunes 02:00 NY, su cron

        await new BoostBonusJob(mediator.Object, Mock.Of<ILogger<BoostBonusJob>>(), reloj.Object)
            .ExecuteAsync(CancellationToken.None);

        semana.Should().Be(new DateTime(2026, 3, 23), "la semana del 23 al 29 cerro el domingo");
    }

    [Fact]
    public async Task Presidential_un_mes_pasado_sin_pagos_queda_marcado_y_el_mes_en_curso_no()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 30, CommissionCategoryId = 4, Name = "Presidential", IsActive = true,
            LifeTimeRank = 5, Percentage = 20, CreatedBy = "seed", CreationDate = Ahora
        });
        await db.SaveChangesAsync();
        var (reloj, usuario) = Contexto();
        var handler = new CalculatePresidentialBonusHandler(db, reloj.Object, usuario.Object);
        var febrero = new DateTime(2026, 2, 1);

        var primera = await handler.Handle(new CalculatePresidentialBonusCommand(febrero), CancellationToken.None);
        var segunda = await handler.Handle(new CalculatePresidentialBonusCommand(febrero), CancellationToken.None);
        await handler.Handle(new CalculatePresidentialBonusCommand(new DateTime(2026, 3, 1)), CancellationToken.None);

        primera.IsSuccess.Should().BeTrue();
        segunda.ErrorCode.Should().Be("ALREADY_CALCULATED");
        var marca = await db.CommissionPeriodRuns.SingleAsync();
        marca.Bonus.Should().Be(CommissionPeriodRun.Presidential);
        marca.PeriodStart.Should().Be(febrero);
    }

    [Fact]
    public async Task El_job_del_Presidential_del_dia_1_calcula_el_mes_que_termino()
    {
        DateTime? mes = null;
        var mediator = new Mock<IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<CalculatePresidentialBonusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>(
                (req, _) => mes = ((CalculatePresidentialBonusCommand)req).PeriodDate)
            .ReturnsAsync(Result<CalculationResultResponse>.Success(new CalculationResultResponse()));
        var (reloj, _) = Contexto(new DateTime(2026, 4, 1, 4, 0, 0));

        await new PresidentialBonusJob(mediator.Object, Mock.Of<ILogger<PresidentialBonusJob>>(), reloj.Object)
            .ExecuteAsync(CancellationToken.None);

        new DateTime(mes!.Value.Year, mes.Value.Month, 1).Should().Be(new DateTime(2026, 3, 1));
    }
}
