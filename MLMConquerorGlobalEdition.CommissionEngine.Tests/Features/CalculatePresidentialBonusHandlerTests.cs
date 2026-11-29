using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculatePresidentialBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

public class CalculatePresidentialBonusHandlerTests
{
    private static readonly DateTime FixedNow = new(2026, 4, 1, 4, 0, 0, DateTimeKind.Utc);
    /// <summary>El mes que cerro a la hora <see cref="FixedNow"/> (el 1 de abril): marzo.</summary>
    private static readonly DateTime Marzo = new(2026, 3, 1);

    private static Mock<IDateTimeProvider> BuildClock(DateTime? at = null)
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(at ?? FixedNow);
        return m;
    }

    private static Mock<ICurrentUserService> BuildUser()
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(u => u.UserId).Returns("system");
        return m;
    }

    private static CommissionType BuildPresidentialType(int id, int lifeTimeRank = 5,
        decimal percentage = 1) => new()
    {
        Id               = id,
        Name             = $"Presidential-{id}",
        IsActive         = true,
        IsPaidOnSignup   = false,
        CommissionCategoryId = 4,   // Leadership Bonuses: el Presidential se elige por categoria y porcentaje
        LifeTimeRank     = lifeTimeRank,
        Percentage       = percentage,
        PaymentDelayDays = 0,
        CreatedBy        = "seed",
        CreationDate     = FixedNow
    };

    private static RankDefinition BuildRankDefinition(int id, int sortOrder) => new()
    {
        Id           = id,
        Name         = $"Rank-{sortOrder}",
        SortOrder    = sortOrder,
        Status       = RankDefinitionStatus.Active,
        CreatedBy    = "seed",
        CreationDate = FixedNow
    };

    private static MemberRankHistory BuildRankHistory(string memberId, int rankId) => new()
    {
        MemberId         = memberId,
        RankDefinitionId = rankId,
        AchievedAt       = FixedNow.AddMonths(-2),
        CreatedBy        = "seed",
        CreationDate     = FixedNow.AddMonths(-2),
        LastUpdateDate   = FixedNow.AddMonths(-2)
    };

    private static Orders BuildOrder(string id, decimal total = 1000) => new()
    {
        Id             = id,
        MemberId       = "AMB-ANY",
        TotalAmount    = total,
        Status         = OrderStatus.Completed,
        OrderDate      = FixedNow,
        CreatedBy      = "seed",
        CreationDate   = FixedNow,
        LastUpdateDate = FixedNow
    };

    [Fact]
    public async Task Handle_WhenNoPresidentialTypes_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();
        var handler = new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculatePresidentialBonusCommand(null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("NO_PRESIDENTIAL_TYPES");
    }

    [Fact]
    public async Task Handle_WhenAlreadyRanForMonth_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1));

        var monthStart = Marzo;
        await db.CommissionEarnings.AddAsync(new CommissionEarning
        {
            BeneficiaryMemberId = "AMB-001",
            CommissionTypeId    = 1,
            Amount              = 100,
            Status              = CommissionEarningStatus.Pending,
            EarnedDate          = monthStart,
            PaymentDate         = monthStart.AddDays(7),
            PeriodDate          = monthStart,
            CreatedBy           = "seed",
            CreationDate        = monthStart,
            LastUpdateDate      = monthStart
        });
        await db.SaveChangesAsync();

        var handler = new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculatePresidentialBonusCommand(monthStart), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("ALREADY_CALCULATED");
    }

    [Fact]
    public async Task Handle_WhenNoMembersQualify_SkipsWithSuccess()
    {
        await using var db = InMemoryDbHelper.Create();
        // Requires lifetime rank sort order >= 5, but no members have it
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1, lifeTimeRank: 5));
        await db.RankDefinitions.AddAsync(BuildRankDefinition(1, sortOrder: 3));
        await db.MemberRankHistories.AddAsync(BuildRankHistory("AMB-001", rankId: 1));
        await db.Orders.AddAsync(BuildOrder("ORD-001", total: 10000));
        await db.SaveChangesAsync();

        var handler = new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(0);
    }

    [Fact]
    public async Task Handle_WhenMembersQualify_PaysWeakLegByPercentage()
    {
        await using var db = InMemoryDbHelper.Create();
        // Each qualifying member earns weakLeg × percentage / 100. Members must
        // also be placed in the dual team tree so leg points are available.
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1, lifeTimeRank: 5, percentage: 1));
        await db.RankDefinitions.AddAsync(BuildRankDefinition(1, sortOrder: 6));
        await db.MemberRankHistories.AddRangeAsync(
            BuildRankHistory("AMB-001", rankId: 1),
            BuildRankHistory("AMB-002", rankId: 1));
        await db.DualTeamTree.AddRangeAsync(
            BuildDualNode("AMB-001", left: 5000, right: 8000),  // weakLeg=5000 → 50
            BuildDualNode("AMB-002", left: 2000, right: 7000)); // weakLeg=2000 → 20
        await db.SaveChangesAsync();

        var handler = new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(2);
        result.Value.TotalAmountCalculated.Should().Be(70);

        var earnings = db.CommissionEarnings.ToList();
        earnings.Should().HaveCount(2);
        earnings.Single(e => e.BeneficiaryMemberId == "AMB-001").Amount.Should().Be(50);
        earnings.Single(e => e.BeneficiaryMemberId == "AMB-002").Amount.Should().Be(20);
    }

    // ── Datos al cierre del mes, rendimiento y fecha de pago ────────────────────────────────────────────────────────

    private static DailyPointsSnapshot Foto(string memberId, DateTime dia, int left, int right) => new()
    {
        MemberId = memberId, SnapshotDate = dia, LeftLegPoints = left, RightLegPoints = right
    };

    [Fact]
    public async Task Usa_las_piernas_de_la_foto_del_ultimo_dia_del_mes_y_no_las_de_hoy()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1, lifeTimeRank: 5, percentage: 20));
        await db.RankDefinitions.AddAsync(BuildRankDefinition(1, sortOrder: 5));
        await db.MemberRankHistories.AddAsync(BuildRankHistory("AMB-001", rankId: 1));
        // Hoy (1 de abril) sus piernas son otras: 9000/9000. Al cierre de marzo eran 1000/400.
        await db.DualTeamTree.AddAsync(BuildDualNode("AMB-001", left: 9000, right: 9000));
        await db.DailyPointsSnapshots.AddRangeAsync(
            Foto("AMB-001", new DateTime(2026, 3, 31), 1000, 400),
            Foto("AMB-001", new DateTime(2026, 3, 30), 5000, 5000)); // otro dia: no cuenta
        await db.SaveChangesAsync();

        var result = await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorCode);
        var pago = db.CommissionEarnings.Single();
        pago.Amount.Should().Be(80m, "20 % de la pierna debil al cierre (400)");
        pago.Notes.Should().Contain("snapshot 2026-03-31");
        result.Value!.SkippedReasons.Should().NotContain(r => r.Contains("live"));
    }

    [Fact]
    public async Task Sin_foto_del_ultimo_dia_usa_las_piernas_de_ahora_y_lo_avisa()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1, lifeTimeRank: 5, percentage: 20));
        await db.RankDefinitions.AddAsync(BuildRankDefinition(1, sortOrder: 5));
        await db.MemberRankHistories.AddAsync(BuildRankHistory("AMB-001", rankId: 1));
        await db.DualTeamTree.AddAsync(BuildDualNode("AMB-001", left: 900, right: 500));
        await db.SaveChangesAsync();

        var result = await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorCode);
        db.CommissionEarnings.Single().Amount.Should().Be(100m, "20 % de la pierna debil de ahora (500)");
        result.Value!.SkippedReasons.Should().Contain(r => r.Contains("No daily points snapshot for 2026-03-31"));
    }

    [Fact]
    public async Task El_rango_de_por_vida_cuenta_solo_lo_logrado_antes_del_cierre_del_mes()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1, lifeTimeRank: 5, percentage: 20));
        await db.RankDefinitions.AddRangeAsync(BuildRankDefinition(1, sortOrder: 4), BuildRankDefinition(2, sortOrder: 5));
        // AMB-001 era Titanium en marzo y llego a Jade el 1 de abril: marzo no le paga.
        var titanium = BuildRankHistory("AMB-001", rankId: 1);
        var jade = BuildRankHistory("AMB-001", rankId: 2);
        jade.AchievedAt = new DateTime(2026, 4, 1, 0, 0, 1);
        // AMB-002 llego a Jade el ultimo segundo de marzo: si cuenta.
        var jade2 = BuildRankHistory("AMB-002", rankId: 2);
        jade2.AchievedAt = new DateTime(2026, 3, 31, 23, 59, 59);
        await db.MemberRankHistories.AddRangeAsync(titanium, jade, jade2);
        await db.DailyPointsSnapshots.AddRangeAsync(
            Foto("AMB-001", new DateTime(2026, 3, 31), 1000, 1000),
            Foto("AMB-002", new DateTime(2026, 3, 31), 1000, 1000));
        await db.SaveChangesAsync();

        var result = await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorCode);
        db.CommissionEarnings.Select(e => e.BeneficiaryMemberId).Should().Equal("AMB-002");
    }

    [Theory]
    [InlineData(15, 2026, 4, 15)] // el valor de la base: "Paid on the 15th" del mes siguiente
    [InlineData(0, 2026, 3, 31)]  // 0: el ultimo dia del mes calculado
    public async Task La_fecha_de_pago_es_PaymentDelayDays_despues_del_ultimo_dia_del_mes(int demora, int y, int m, int d)
    {
        await using var db = InMemoryDbHelper.Create();
        var tipo = BuildPresidentialType(id: 1, lifeTimeRank: 5, percentage: 20);
        tipo.PaymentDelayDays = demora;
        await db.CommissionTypes.AddAsync(tipo);
        await db.RankDefinitions.AddAsync(BuildRankDefinition(1, sortOrder: 5));
        await db.MemberRankHistories.AddAsync(BuildRankHistory("AMB-001", rankId: 1));
        await db.DailyPointsSnapshots.AddAsync(Foto("AMB-001", new DateTime(2026, 3, 31), 1000, 1000));
        await db.SaveChangesAsync();

        await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(Marzo), CancellationToken.None);

        db.CommissionEarnings.Single().PaymentDate.Should().Be(new DateTime(y, m, d));
    }

    [Fact]
    public async Task La_fecha_de_pago_con_15_es_el_15_del_mes_siguiente_en_cualquier_mes()
    {
        foreach (var mes in Enumerable.Range(1, 12).Select(i => new DateTime(2026, i, 1)))
            MLMConquerorGlobalEdition.CommissionEngine.Features.Comun.ReglasDePeriodo.FechaDePagoMensual(mes, 15)
                .Should().Be(new DateTime(mes.AddMonths(1).Year, mes.AddMonths(1).Month, 15));
    }

    [Theory]
    [InlineData(2026, 4, "PERIOD_NOT_CLOSED")] // el mes en curso (1 de abril)
    [InlineData(2026, 5, "FUTURE_PERIOD")]
    public async Task Solo_se_calculan_meses_cerrados(int y, int m, string codigo)
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1));
        await db.SaveChangesAsync();

        var r = await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(new DateTime(y, m, 1)), CancellationToken.None);

        r.ErrorCode.Should().Be(codigo);
        db.CommissionPeriodRuns.Should().BeEmpty();
    }

    [Fact]
    public async Task Sin_fecha_calcula_el_mes_que_acaba_de_cerrar()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildPresidentialType(id: 1));
        await db.SaveChangesAsync();

        var r = await new CalculatePresidentialBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculatePresidentialBonusCommand(null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        r.Value!.PeriodDate.Should().Be(Marzo);
    }

    private static DualTeamEntity BuildDualNode(string memberId, decimal left, decimal right) => new()
    {
        MemberId       = memberId,
        ParentMemberId = null,
        Side           = TreeSide.Left,
        LeftLegPoints  = left,
        RightLegPoints = right,
        CreatedBy      = "seed",
        CreationDate   = FixedNow,
        LastUpdateDate = FixedNow
    };
}
