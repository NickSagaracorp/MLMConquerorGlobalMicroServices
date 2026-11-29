using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Enums;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

public class CalculateMatchingBonusHandlerTests
{
    /// <summary>El dia que se calcula en las pruebas.</summary>
    private static readonly DateTime FixedNow = new(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>La corrida: el dia siguiente, como el job nocturno (solo se calculan dias cerrados).</summary>
    private static readonly DateTime Corrida = FixedNow.Date.AddDays(1).AddMinutes(30);

    private static Mock<IDateTimeProvider> BuildClock(DateTime? at = null)
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(at ?? Corrida);
        return m;
    }

    private static Mock<ICurrentUserService> BuildUser()
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(u => u.UserId).Returns("system");
        return m;
    }

    private static MemberProfile BuildMember(string memberId, string? sponsor = null) => new()
    {
        MemberId        = memberId,
        FirstName       = "Test",
        LastName        = "Member",
        MemberType      = MemberType.Ambassador,
        Status          = MemberAccountStatus.Active,
        EnrollDate      = FixedNow.AddMonths(-3),
        Country         = "US",
        SponsorMemberId = sponsor,
        CreatedBy       = "seed",
        LastUpdateDate  = FixedNow
    };

    private static CommissionType BuildBaseType(int id = 1) => new()
    {
        Id               = id,
        Name             = "DailyResidual-Silver",
        IsActive         = true,
        ResidualBased    = true,
        ResidualOverCommissionType = 0,
        Percentage       = 0,
        Amount      = 50,
        PaymentDelayDays = 0,
        CreatedBy        = "seed",
        CreationDate     = FixedNow
    };

    private static CommissionType BuildMatchingType(int id = 2, int baseTypeId = 1,
        double matchingPct = 20) => new()
    {
        Id                         = id,
        Name                       = "MatchingBonus",
        IsActive                   = true,
        ResidualBased              = true,
        ResidualOverCommissionType = baseTypeId,
        ResidualPercentage         = matchingPct,
        Percentage                 = 0,
        PaymentDelayDays           = 0,
        CreatedBy                  = "seed",
        CreationDate               = FixedNow
    };

    private static CommissionEarning BuildBaseEarning(string beneficiary, DateTime periodDate,
        decimal amount = 50, int commTypeId = 1) => new()
    {
        BeneficiaryMemberId = beneficiary,
        CommissionTypeId    = commTypeId,
        Amount              = amount,
        Status              = CommissionEarningStatus.Pending,
        EarnedDate          = periodDate,
        PaymentDate         = periodDate.AddDays(7),
        PeriodDate          = periodDate,
        CreatedBy           = "seed",
        CreationDate        = periodDate,
        LastUpdateDate      = periodDate
    };

    [Fact]
    public async Task Sin_tipos_de_Matching_activos_esta_apagado_y_no_es_error()
    {
        await using var db = InMemoryDbHelper.Create();
        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(0);
        result.Value.SkippedReasons.Should().ContainSingle(r => r.Contains("apagado"));
    }

    [Fact]
    public async Task Handle_WhenAlreadyRanForPeriod_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1));

        var periodDate = FixedNow.Date;
        await db.CommissionEarnings.AddAsync(new CommissionEarning
        {
            BeneficiaryMemberId = "AMB-001",
            CommissionTypeId    = 2,
            Amount              = 10,
            Status              = CommissionEarningStatus.Pending,
            EarnedDate          = periodDate,
            PaymentDate         = periodDate.AddDays(7),
            PeriodDate          = periodDate,
            CreatedBy           = "seed",
            CreationDate        = periodDate,
            LastUpdateDate      = periodDate
        });
        await db.SaveChangesAsync();

        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(periodDate), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("ALREADY_CALCULATED");
    }

    [Fact]
    public async Task Handle_WhenNoBaseEarningsForPeriod_SkipsWithSuccess()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1));
        // No base commission earnings seeded
        await db.SaveChangesAsync();

        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(0);
    }

    [Fact]
    public async Task Handle_WhenDownlineHasBaseEarnings_CreatesSponsorMatchingBonus()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 20));
        await db.MemberProfiles.AddAsync(BuildMember("AMB-DOWNLINE", sponsor: "AMB-SPONSOR"));

        var periodDate = FixedNow.Date;
        // Downline earned $50 in base residual
        await db.CommissionEarnings.AddAsync(
            BuildBaseEarning("AMB-DOWNLINE", periodDate, amount: 50, commTypeId: 1));
        await db.SaveChangesAsync();

        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(periodDate), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(1);
        // 20% of $50 = $10
        result.Value.TotalAmountCalculated.Should().Be(10);

        var earning = db.CommissionEarnings
            .Single(e => e.CommissionTypeId == 2);
        earning.BeneficiaryMemberId.Should().Be("AMB-SPONSOR");
        earning.Amount.Should().Be(10);
    }

    [Fact]
    public async Task Handle_AggregatesTotalEarningsPerDownlineMember()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 10));
        await db.MemberProfiles.AddAsync(BuildMember("AMB-DOWNLINE", sponsor: "AMB-SPONSOR"));

        var periodDate = FixedNow.Date;
        // Two base earnings for the same downline member in the same period
        await db.CommissionEarnings.AddRangeAsync(
            BuildBaseEarning("AMB-DOWNLINE", periodDate, amount: 50, commTypeId: 1),
            BuildBaseEarning("AMB-DOWNLINE", periodDate, amount: 30, commTypeId: 1));
        await db.SaveChangesAsync();

        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(periodDate), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(1);
        // 10% of ($50 + $30) = $8
        result.Value.TotalAmountCalculated.Should().Be(8);
    }

    [Fact]
    public async Task Handle_WhenCalledTwice_IsIdempotent()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 20));
        await db.MemberProfiles.AddAsync(BuildMember("AMB-DOWNLINE", sponsor: "AMB-SPONSOR"));

        var periodDate = FixedNow.Date;
        await db.CommissionEarnings.AddAsync(
            BuildBaseEarning("AMB-DOWNLINE", periodDate, amount: 50, commTypeId: 1));
        await db.SaveChangesAsync();

        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);
        await handler.Handle(new CalculateMatchingBonusCommand(periodDate), CancellationToken.None);

        // Second call for the same period returns failure (already calculated)
        var result = await handler.Handle(
            new CalculateMatchingBonusCommand(periodDate), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("ALREADY_CALCULATED");
        db.CommissionEarnings.Where(e => e.CommissionTypeId == 2).Should().HaveCount(1);
    }

    [Fact]
    public async Task Con_el_tipo_inactivo_no_paga_aunque_haya_residual_de_la_linea()
    {
        await using var db = InMemoryDbHelper.Create();
        var tipo = BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 20);
        tipo.IsActive = false;
        await db.CommissionTypes.AddAsync(tipo);
        await db.MemberProfiles.AddAsync(BuildMember("AMB-DOWNLINE", sponsor: "AMB-SPONSOR"));
        await db.CommissionEarnings.AddAsync(BuildBaseEarning("AMB-DOWNLINE", FixedNow.Date, amount: 50, commTypeId: 1));
        await db.SaveChangesAsync();

        var result = await new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.RecordsCreated.Should().Be(0);
        db.CommissionEarnings.Count(e => e.CommissionTypeId == 2).Should().Be(0);
    }

    [Fact]
    public async Task Sobre_el_residual_diario_lee_la_tabla_nueva_del_residual()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddRangeAsync(BuildBaseType(id: 1), BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 10));
        await db.MemberProfiles.AddRangeAsync(
            BuildMember("AMB-A", sponsor: "AMB-SPONSOR"), BuildMember("AMB-B", sponsor: "AMB-SPONSOR"));
        var dia = FixedNow.Date;
        DailyResidualEarning Residual(string m, decimal monto, DateTime fecha,
            CommissionEarningStatus estado = CommissionEarningStatus.Pending) => new()
        {
            BeneficiaryMemberId = m, Amount = monto, EarnedDate = fecha, Status = estado,
            CreatedBy = "seed", CreationDate = fecha
        };
        await db.DailyResidualEarnings.AddRangeAsync(
            Residual("AMB-A", 50, dia.AddHours(2)),
            Residual("AMB-B", 30, dia.AddHours(2)),
            Residual("AMB-B", 99, dia.AddDays(-1).AddHours(2)),                      // otro dia
            Residual("AMB-A", 77, dia.AddHours(2), CommissionEarningStatus.Cancelled)); // cancelado
        await db.SaveChangesAsync();

        var result = await new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculateMatchingBonusCommand(dia), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var pago = db.CommissionEarnings.Single(e => e.CommissionTypeId == 2);
        pago.BeneficiaryMemberId.Should().Be("AMB-SPONSOR");
        pago.Amount.Should().Be(8m); // 10% de (50 + 30)
    }

    // ── Base por tipo, marca del dia y reglas del periodo ───────────────────────────────────────────────────────────

    private static DailyResidualEarning ResidualDe(string m, decimal monto, DateTime fecha, int? rango) => new()
    {
        BeneficiaryMemberId = m, Amount = monto, EarnedDate = fecha, Status = CommissionEarningStatus.Pending,
        CurrentRankId = rango, CreatedBy = "seed", CreationDate = fecha
    };

    [Fact]
    public async Task Sobre_un_DTR_de_un_rango_suma_solo_lo_pagado_por_ese_rango()
    {
        // DailyResidualEarnings no guarda el tipo, pero si el rango por el que se pago (CurrentRankId): el Matching
        // sobre el DTR - Silver (CurrentRank 1) suma solo lo pagado como Silver, no todo el residual del dia.
        await using var db = InMemoryDbHelper.Create();
        var silver = BuildBaseType(id: 1); silver.CurrentRank = 1;
        var gold = BuildBaseType(id: 3); gold.CurrentRank = 2; gold.Name = "DailyResidual-Gold";
        await db.CommissionTypes.AddRangeAsync(silver, gold, BuildMatchingType(id: 2, baseTypeId: 1, matchingPct: 10));
        await db.RankDefinitions.AddRangeAsync(
            new Domain.Entities.Rank.RankDefinition { Id = 11, Name = "Silver", SortOrder = 1, CreatedBy = "seed" },
            new Domain.Entities.Rank.RankDefinition { Id = 12, Name = "Gold", SortOrder = 2, CreatedBy = "seed" });
        await db.MemberProfiles.AddRangeAsync(
            BuildMember("AMB-A", sponsor: "AMB-SPONSOR"), BuildMember("AMB-B", sponsor: "AMB-SPONSOR"),
            BuildMember("AMB-C", sponsor: "AMB-SPONSOR"));
        var dia = FixedNow.Date;
        await db.DailyResidualEarnings.AddRangeAsync(
            ResidualDe("AMB-A", 4, dia.AddHours(23), rango: 11),    // Silver: cuenta
            ResidualDe("AMB-B", 10, dia.AddHours(23), rango: 12),   // Gold: no cuenta
            ResidualDe("AMB-C", 50, dia.AddHours(23), rango: null)); // sin rango (historico): no cuenta
        await db.SaveChangesAsync();

        var result = await new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculateMatchingBonusCommand(dia), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorCode);
        db.CommissionEarnings.Single(e => e.CommissionTypeId == 2).Amount.Should().Be(0.4m); // 10% de 4
    }

    [Fact]
    public async Task Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1));
        await db.SaveChangesAsync();
        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var primera = await handler.Handle(new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None);
        var segunda = await handler.Handle(new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None);

        primera.IsSuccess.Should().BeTrue();
        primera.Value!.RecordsCreated.Should().Be(0);
        segunda.ErrorCode.Should().Be("ALREADY_CALCULATED");
        var marca = db.CommissionPeriodRuns.Single();
        (marca.Bonus, marca.PeriodStart).Should().Be((CommissionPeriodRun.Matching, FixedNow.Date));
    }

    [Fact]
    public async Task Sobre_el_residual_diario_espera_a_que_el_residual_del_dia_este_calculado()
    {
        // Sin el residual del dia, el Matching pagaria sobre cero y marcaria el dia.
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddRangeAsync(BuildBaseType(id: 1), BuildMatchingType(id: 2, baseTypeId: 1));
        await db.SaveChangesAsync();
        var handler = new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object);

        var antes = await handler.Handle(new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None);

        antes.ErrorCode.Should().Be("RESIDUAL_NOT_CALCULATED");
        db.CommissionPeriodRuns.Should().BeEmpty();

        // Con la marca del residual (aunque no haya pagado a nadie), ya se calcula.
        db.CommissionPeriodRuns.Add(new CommissionPeriodRun
        {
            Bonus = CommissionPeriodRun.DailyResidual, PeriodStart = FixedNow.Date, CreatedBy = "t", CreationDate = Corrida
        });
        await db.SaveChangesAsync();
        (await handler.Handle(new CalculateMatchingBonusCommand(FixedNow.Date), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, "PERIOD_NOT_CLOSED")]
    [InlineData(1, "FUTURE_PERIOD")]
    public async Task Solo_se_calculan_dias_cerrados(int dias, string codigo)
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1));
        await db.SaveChangesAsync();

        var r = await new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculateMatchingBonusCommand(Corrida.Date.AddDays(dias)), CancellationToken.None);

        r.ErrorCode.Should().Be(codigo);
        db.CommissionPeriodRuns.Should().BeEmpty();
    }

    [Fact]
    public async Task Sin_fecha_calcula_el_dia_que_acaba_de_cerrar()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.CommissionTypes.AddAsync(BuildMatchingType(id: 2, baseTypeId: 1));
        await db.SaveChangesAsync();

        var r = await new CalculateMatchingBonusHandler(db, BuildClock().Object, BuildUser().Object)
            .Handle(new CalculateMatchingBonusCommand(null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        r.Value!.PeriodDate.Should().Be(FixedNow.Date);
    }
}
