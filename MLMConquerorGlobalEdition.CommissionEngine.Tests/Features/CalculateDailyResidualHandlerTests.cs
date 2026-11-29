using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Plan de compensacion, p. 9 y 16: el Dual Team Residual de cada dia se paga por el rango ACTUAL que
/// el ambassador califica ese dia, con los topes por pierna, la puerta universal y todos los ejes del
/// rango (desde Titanium, Dual Team y Enrollment Team). La calificacion es la del motor de rangos.
/// </summary>
public class CalculateDailyResidualHandlerTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27, 12, 0, 0);
    /// <summary>El unico dia que se puede calcular a la hora <see cref="Ahora"/>: el que acaba de cerrar.</summary>
    private static readonly DateTime Ayer = Ahora.Date.AddDays(-1);

    private static Mock<IDateTimeProvider> Reloj()
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(Ahora);
        return m;
    }

    private static Mock<ICurrentUserService> Usuario()
    {
        var m = new Mock<ICurrentUserService>();
        m.Setup(u => u.UserId).Returns("system");
        return m;
    }

    private static CalculateDailyResidualHandler Manejador(AppDbContext db) => new(
        db, Reloj().Object, Usuario().Object,
        new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db)));

    /// <summary>Silver (ET 18, 66 %), Gold (ET 72, 50 %) y Titanium (DT 350 y ET 175, 50 %), con su residual.</summary>
    private static void Rangos(AppDbContext db)
    {
        void Rango(int id, string nombre, int orden, int dt, int et, double tope, decimal residual)
        {
            db.RankDefinitions.Add(new RankDefinition { Id = id, Name = nombre, SortOrder = orden, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
            db.RankRequirements.Add(new RankRequirement
            {
                RankDefinitionId = id, LevelNo = 1, PersonalPoints = 1, ExternalMembers = 0, SalesVolume = 0,
                TeamPoints = dt, MaxTeamPointsPerBranch = dt > 0 ? tope : 0,
                EnrollmentTeam = et, MaxEnrollmentTeamPointsPerBranch = tope,
                RankDescription = nombre, CurrentRankDescription = nombre, CreatedBy = "t",
            });
            db.CommissionTypes.Add(new CommissionType
            {
                Id = 100 + id, Name = $"DTR – {nombre}", CommissionCategoryId = 3, IsActive = true, ResidualBased = true,
                CurrentRank = orden, Amount = residual, TeamPoints = dt > 0 ? dt : et, IsEnrollmentBased = dt == 0,
                CreatedBy = "t",
            });
        }
        Rango(1, "Silver", 1, 0, 18, 0.66, 4m);
        Rango(2, "Gold", 2, 0, 72, 0.5, 10m);
        Rango(4, "Titanium", 4, 350, 175, 0.5, 25m);
        db.Products.Add(new Product { Id = "elite", Name = "Elite", Description = "E", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m, QualificationPoins = 6, IsActive = true, CreatedBy = "t" });
    }

    /// <summary>Un miembro con perfil y, si se pide, membresia Elite activa (6 puntos).</summary>
    private static void Miembro(AppDbContext db, string id, string? patrocinador = null, bool eliteActiva = true,
        MemberType tipo = MemberType.Ambassador)
    {
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = id, FirstName = id, LastName = "T", Country = "US",
            SponsorMemberId = patrocinador, MemberType = tipo, Status = MemberAccountStatus.Active,
            EnrollDate = Ahora.AddMonths(-3), CreatedBy = "t",
        });
        if (!eliteActiva) return;
        db.Orders.Add(new Orders { Id = $"o-{id}", MemberId = id, TotalAmount = 99m, Status = OrderStatus.Completed, OrderDate = Ahora, CreatedBy = "t" });
        db.OrderDetails.Add(new OrderDetail { OrderId = $"o-{id}", ProductId = "elite", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active, StartDate = Ahora,
            LastOrderId = $"o-{id}", CreatedBy = "t",
        });
    }

    /// <summary>
    /// A con dos inscritos directos B y C (los tres con Elite activa: puntos personales de clientes 18,
    /// cumple la puerta) y las ramas y piernas que pida la prueba.
    /// </summary>
    private static async Task<AppDbContext> EscenarioAsync(
        int ramaB, int ramaC, int izquierda = 0, int derecha = 0, bool conPuerta = true, MemberType tipoDeA = MemberType.Ambassador)
    {
        var db = InMemoryDbHelper.Create();
        Rangos(db);
        Miembro(db, "A", tipo: tipoDeA, eliteActiva: conPuerta);
        Miembro(db, "B", "A", eliteActiva: conPuerta);
        Miembro(db, "C", "A", eliteActiva: conPuerta);
        db.GenealogyTree.AddRange(
            new GenealogyEntity { MemberId = "B", ParentMemberId = "A", HierarchyPath = "/A/B/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "C", ParentMemberId = "A", HierarchyPath = "/A/C/", Level = 1, CreatedBy = "t" });
        db.MemberStatistics.AddRange(
            new MemberStatisticEntity { MemberId = "A", PersonalPoints = 6, EnrollmentPoints = ramaB + ramaC + 6, DualTeamPoints = izquierda + derecha },
            new MemberStatisticEntity { MemberId = "B", PersonalPoints = 6, EnrollmentPoints = ramaB },
            new MemberStatisticEntity { MemberId = "C", PersonalPoints = 6, EnrollmentPoints = ramaC });
        db.DualTeamTree.Add(new DualTeamEntity { MemberId = "A", LeftLegPoints = izquierda, RightLegPoints = derecha, CreatedBy = "t" });
        await db.SaveChangesAsync();
        // Las altas de membresia de arriba pasan por los deltas de puntos (QualifiedTeamCountsInterceptor),
        // que reescriben PersonalPoints al guardar; se fijan despues, como los dejaria el job de estadisticas.
        foreach (var st in db.MemberStatistics) st.PersonalPoints = 6;
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<List<DailyResidualEarning>> CalcularAsync(AppDbContext db)
    {
        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);
        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        return db.DailyResidualEarnings.Where(e => e.BeneficiaryMemberId == "A").ToList();
    }

    [Fact]
    public async Task Con_todos_los_tipos_apagados_escribe_la_foto_sin_pagos_y_marca_el_dia()
    {
        // Apagar el residual (IsActive de todos los DTR) apaga los pagos, no la foto ni el historial de los arboles.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        foreach (var t in db.CommissionTypes) t.IsActive = false;
        await db.SaveChangesAsync();

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        r.Value!.RecordsCreated.Should().Be(0);
        r.Value.SkippedReasons.Should().ContainSingle().Which.Should().Contain("off");
        db.DailyResidualEarnings.Should().BeEmpty();
        db.DailyPointsSnapshots.Select(s => s.MemberId).Should().BeEquivalentTo(new[] { "A", "B", "C" });
        db.DailyPointsSnapshots.Single(s => s.MemberId == "A").QualifiedRankId.Should().Be(1, "la foto sigue con el rango");
        db.DailyPointsSnapshots.Single(s => s.MemberId == "A").ResidualAmount.Should().Be(0, "lo que se pago: nada");
        var marca = db.CommissionPeriodRuns.Single();
        (marca.Bonus, marca.PeriodStart, marca.RecordsCreated).Should().Be((CommissionPeriodRun.DailyResidual, Ayer, 0));
    }

    [Fact]
    public async Task Un_dia_sin_pagos_queda_marcado_y_no_se_vuelve_a_calcular()
    {
        // Nadie califica (sin la puerta universal): antes el dia no dejaba rastro y se podia volver a correr sin aviso.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6, conPuerta: false);

        var primera = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);
        var segunda = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);

        primera.IsSuccess.Should().BeTrue(primera.ErrorCode);
        primera.Value!.RecordsCreated.Should().Be(0);
        segunda.ErrorCode.Should().Be("ALREADY_CALCULATED");
        db.CommissionPeriodRuns.Single().PeriodStart.Should().Be(Ayer);
    }

    [Fact]
    public async Task Los_pagos_y_la_marca_del_dia_van_juntos()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);

        var marca = db.CommissionPeriodRuns.Single();
        (marca.RecordsCreated, marca.TotalAmount).Should().Be((r.Value!.RecordsCreated, r.Value.TotalAmountCalculated));
        db.DailyResidualEarnings.Should().HaveCount(marca.RecordsCreated);
    }

    [Fact]
    public async Task No_se_calcula_dos_veces_el_mismo_dia()
    {
        await using var db = await EscenarioAsync(12, 6);
        db.DailyResidualEarnings.Add(new DailyResidualEarning
        {
            BeneficiaryMemberId = "X", Amount = 4m, EarnedDate = Ayer.AddHours(23), Status = CommissionEarningStatus.Pending, CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        // Un dia de antes de la marca: basta un pago fechado ese dia.
        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);

        r.ErrorCode.Should().Be("ALREADY_CALCULATED");
    }

    [Fact]
    public async Task Paga_Silver_cuando_califica_Silver_y_guarda_la_foto_del_rango_actual()
    {
        // Ramas 12 y 6, con tope de 12 por rama: 18 elegibles = Silver.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);

        var e = (await CalcularAsync(db)).Single();

        e.Amount.Should().Be(4m);
        e.CurrentRankId.Should().Be(1);
        e.EligibleEnrollmentTeamPoints.Should().Be(18);
        e.EligibleDualTeamPoints.Should().Be(0);
        e.PersonalPoints.Should().Be(6);
    }

    [Fact]
    public async Task Los_puntos_por_encima_del_tope_de_una_rama_no_cuentan()
    {
        // 100 puntos de Enrollment Team en bruto (antes pagaba Gold), pero 94 en una sola rama:
        // Silver cuenta 12 de esa rama + 6 = 18 y Gold 36 + 6 = 42 < 72. Califica Silver, no Gold.
        await using var db = await EscenarioAsync(ramaB: 94, ramaC: 6);

        var e = (await CalcularAsync(db)).Single();

        e.Amount.Should().Be(4m);
        e.CurrentRankId.Should().Be(1);
    }

    [Fact]
    public async Task Titanium_pide_tambien_Enrollment_Team()
    {
        // 350 de Dual Team bien repartidos (antes pagaba Titanium), pero solo 18 de Enrollment Team.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6, izquierda: 175, derecha: 175);

        var e = (await CalcularAsync(db)).Single();

        e.Amount.Should().Be(4m, "sin los 175 de Enrollment Team no es Titanium: su rango actual es Silver");
        e.CurrentRankId.Should().Be(1);
    }

    [Fact]
    public async Task Paga_solo_el_rango_mas_alto_que_califica()
    {
        await using var db = await EscenarioAsync(ramaB: 88, ramaC: 88, izquierda: 200, derecha: 175);

        var e = (await CalcularAsync(db)).Single();

        e.Amount.Should().Be(25m);
        e.CurrentRankId.Should().Be(4);
        e.EligibleDualTeamPoints.Should().Be(350);
        e.EligibleEnrollmentTeamPoints.Should().Be(175);
    }

    [Fact]
    public async Task Sin_la_puerta_universal_no_hay_rango_ni_residual()
    {
        // Mismos puntos de equipo, pero nadie tiene membresia activa: puntos personales de clientes 0.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6, conPuerta: false);

        (await CalcularAsync(db)).Should().BeEmpty();
    }

    [Fact]
    public async Task Los_clientes_externos_no_cobran_residual()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6, tipoDeA: MemberType.ExternalMember);

        (await CalcularAsync(db)).Should().BeEmpty();
    }

    // ── Foto diaria de puntos ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task La_foto_del_dia_lleva_a_todos_los_miembros_con_los_numeros_del_pago()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6, izquierda: 40, derecha: 25);
        // C cancelo su cuenta: no cobra, pero sigue en la foto con sus puntos (la pierna de A no los pierde).
        db.MemberProfiles.Single(m => m.MemberId == "C").Status = MemberAccountStatus.Terminated;
        // D: en el arbol sin estadistica ni membresia.
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "D", FirstName = "D", LastName = "T", Country = "US", SponsorMemberId = "A",
            MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Inactive, EnrollDate = Ahora, CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        await CalcularAsync(db);

        var foto = db.DailyPointsSnapshots.ToDictionary(s => s.MemberId);
        foto.Keys.Should().BeEquivalentTo(new[] { "A", "B", "C", "D" });
        foto.Values.Should().OnlyContain(s => s.SnapshotDate == Ayer);

        var a = foto["A"];
        a.QualifiedRankId.Should().Be(1);
        a.ResidualAmount.Should().Be(db.DailyResidualEarnings.Single(e => e.BeneficiaryMemberId == "A").Amount);
        a.EligibleEnrollmentTeamPoints.Should().Be(18);
        a.LeftLegPoints.Should().Be(40);
        a.RightLegPoints.Should().Be(25);
        a.EnrollmentPoints.Should().Be(24);
        a.MeetsGate.Should().BeTrue();
        a.MembershipLevelId.Should().Be(3);

        foto["C"].AccountStatus.Should().Be(MemberAccountStatus.Terminated);
        foto["C"].EnrollmentPoints.Should().Be(6);
        foto["C"].ResidualAmount.Should().Be(0);
        foto["D"].MembershipLevelId.Should().BeNull();
        foto["D"].EnrollmentPoints.Should().Be(0);
        foto["D"].QualifiedRankId.Should().BeNull();
    }

    [Fact]
    public async Task La_foto_guarda_sponsor_upline_pierna_estadisticas_y_lo_que_cada_uno_aporta_al_rango_que_persigue_su_upline()
    {
        // A califica Gold (ramas 100 y 40, tope 36 por rama = 72) y persigue Titanium: tope 175 por pierna del Dual
        // Team y 88 por rama del Enrollment Team. B va en la pierna izquierda de A y C en la derecha.
        await using var db = await EscenarioAsync(ramaB: 100, ramaC: 40, izquierda: 200, derecha: 25);
        db.DualTeamTree.AddRange(
            new DualTeamEntity { MemberId = "B", ParentMemberId = "A", Side = TreeSide.Left, CreatedBy = "t" },
            new DualTeamEntity { MemberId = "C", ParentMemberId = "A", Side = TreeSide.Right, CreatedBy = "t" });
        await db.SaveChangesAsync();
        // Colocar nodos pasa por los interceptores de estadisticas; se fijan despues, como los dejaria el job.
        var estA = db.MemberStatistics.Single(s => s.MemberId == "A");
        estA.DualTeamSize = 2; estA.EnrollmentTeamSize = 2; estA.QualifiedSponsoredMembers = 2;
        estA.DualteamGrowth = 1; estA.CurrentMonthIncomeGrowth = 12.5m;
        await db.SaveChangesAsync();

        await CalcularAsync(db);

        var foto = db.DailyPointsSnapshots.ToDictionary(s => s.MemberId);
        var a = foto["A"];
        a.QualifiedRankId.Should().Be(2);
        a.PursuedRankId.Should().Be(4);
        (a.EnrollmentSponsorId, a.DualUplineId, a.DualSide).Should().Be(((string?)null, (string?)null, (TreeSide?)null));
        (a.DualTeamPointsToUpline, a.EnrollmentPointsToUpline).Should().Be((0, 0), "A no tiene upline");
        // Las estadisticas tal como quedaron al corte (el residual vacia antes la cola de piernas).
        var corte = db.MemberStatistics.Single(s => s.MemberId == "A");
        (a.DualTeamSize, a.DualTeamPoints).Should().Be((corte.DualTeamSize, corte.DualTeamPoints));
        (a.EnrollmentTeamSize, a.QualifiedSponsoredMembers, a.DualTeamGrowth).Should().Be((2, 2, 1));
        a.CurrentMonthIncomeGrowth.Should().Be(12.5m);

        var b = foto["B"];
        (b.EnrollmentSponsorId, b.DualUplineId, b.DualSide).Should().Be(("A", "A", TreeSide.Left));
        a.LeftLegPoints.Should().BeGreaterThan(175);
        b.DualTeamPointsToUpline.Should().Be(175, "la pierna izquierda de A hasta el tope de Titanium");
        b.EnrollmentPointsToUpline.Should().Be(88, "su rama (100) hasta el tope por rama de Titanium");
        b.PursuedRankId.Should().Be(1, "no califica ninguno: persigue el mas bajo");

        var c = foto["C"];
        (c.DualUplineId, c.DualSide).Should().Be(("A", TreeSide.Right));
        a.RightLegPoints.Should().BeLessThan(175);
        c.DualTeamPointsToUpline.Should().Be(a.RightLegPoints, "la pierna derecha de A al corte, bajo el tope");
        c.EnrollmentPointsToUpline.Should().Be(40);
    }

    [Fact]
    public async Task Solo_la_foto_escribe_la_foto_con_lo_que_ganaria_y_no_crea_pagos_ni_marca_el_dia()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer, SoloFoto: true), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.RecordsCreated.Should().Be(3);
        db.DailyResidualEarnings.Should().BeEmpty();
        db.DailyPointsSnapshots.Single(s => s.MemberId == "A").ResidualAmount.Should().Be(4m, "lo que habria ganado queda en la foto");

        // El dia no queda calculado: el residual de verdad todavia paga.
        db.CommissionPeriodRuns.Should().BeEmpty();
        (await CalcularAsync(db)).Single().Amount.Should().Be(4m);
    }

    [Fact]
    public async Task Solo_la_foto_no_reescribe_la_foto_de_un_dia_ya_calculado()
    {
        // La foto de un dia pagado es la que justifico el pago: SoloFoto no la reemplaza con los datos de ahora.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        await CalcularAsync(db);
        var antes = db.DailyPointsSnapshots.Single(s => s.MemberId == "A").EnrollmentPoints;
        db.MemberStatistics.Single(s => s.MemberId == "A").EnrollmentPoints = 999;
        await db.SaveChangesAsync();

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer, SoloFoto: true), CancellationToken.None);

        r.ErrorCode.Should().Be("ALREADY_CALCULATED");
        db.DailyPointsSnapshots.Single(s => s.MemberId == "A").EnrollmentPoints.Should().Be(antes);
    }

    [Fact]
    public async Task Dos_tipos_activos_con_el_mismo_rango_es_un_error_de_configuracion_claro()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 200, Name = "DTR – Silver bis", CommissionCategoryId = 3, IsActive = true, ResidualBased = true,
            CurrentRank = 1, Amount = 7m, CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ayer), CancellationToken.None);

        r.ErrorCode.Should().Be("AMBIGUOUS_RESIDUAL_TYPES");
        r.Error.Should().Contain("CurrentRank 1").And.Contain("101").And.Contain("200");
        db.DailyResidualEarnings.Should().BeEmpty();
        db.DailyPointsSnapshots.Should().BeEmpty("el dia no se calcula hasta corregir la configuracion");
        db.CommissionPeriodRuns.Should().BeEmpty();
    }

    [Fact]
    public async Task Un_tipo_de_Matching_no_cuenta_como_tipo_del_residual()
    {
        // El Matching tambien es ResidualBased; con un CurrentRank puesto por error no debe pagar residual ni chocar.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 300, Name = "Matching", CommissionCategoryId = 3, IsActive = true, ResidualBased = true,
            ResidualOverCommissionType = 101, ResidualPercentage = 10, CurrentRank = 1, Amount = 99m, CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        (await CalcularAsync(db)).Single().Amount.Should().Be(4m, "paga el DTR - Silver, no el Matching");
    }

    [Fact]
    public async Task El_dia_que_cerro_calculado_al_dia_siguiente_fecha_el_pago_dentro_de_ese_dia()
    {
        // El job corre a las 00:30 NY y calcula ayer: el pago y la foto van al dia que cerro, no al de la corrida.
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        var ayer = Ahora.Date.AddDays(-1);

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(ayer), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        r.Value!.PeriodDate.Should().Be(ayer);
        var e = db.DailyResidualEarnings.Single(x => x.BeneficiaryMemberId == "A");
        e.EarnedDate.Should().Be(ayer.AddDays(1).AddSeconds(-1), "el ultimo segundo del dia que paga");
        db.DailyPointsSnapshots.Select(s => s.SnapshotDate).Distinct().Should().Equal(ayer);

        // La guarda de doble corrida mira el mismo dia.
        (await Manejador(db).Handle(new CalculateDailyResidualCommand(ayer), CancellationToken.None))
            .ErrorCode.Should().Be("ALREADY_CALCULATED");
        // Y hoy no se calcula: todavia no cierra.
        (await Manejador(db).Handle(new CalculateDailyResidualCommand(Ahora.Date), CancellationToken.None))
            .ErrorCode.Should().Be("PERIOD_NOT_CLOSED");
    }

    [Fact]
    public async Task Sin_fecha_calcula_el_dia_que_acaba_de_cerrar()
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);

        var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        r.Value!.PeriodDate.Should().Be(Ayer);
        db.DailyResidualEarnings.Single().EarnedDate.Should().Be(Ayer.AddDays(1).AddSeconds(-1));
    }

    [Theory]
    [InlineData(1, "FUTURE_PERIOD")]            // manana: borraria la foto real con la limpieza de 45 dias
    [InlineData(40, "FUTURE_PERIOD")]
    [InlineData(0, "PERIOD_NOT_CLOSED")]        // hoy: todavia no cierra
    [InlineData(-2, "PERIOD_NOT_RECOMPUTABLE")] // antes de ayer: se pagaria con los datos de hoy
    [InlineData(-30, "PERIOD_NOT_RECOMPUTABLE")]
    public async Task Solo_se_calcula_el_dia_que_acaba_de_cerrar(int dias, string codigo)
    {
        await using var db = await EscenarioAsync(ramaB: 12, ramaC: 6);
        // Una foto real de hace 10 dias: un dia futuro no debe borrarla.
        db.DailyPointsSnapshots.Add(new DailyPointsSnapshot { MemberId = "A", SnapshotDate = Ahora.Date.AddDays(-10) });
        await db.SaveChangesAsync();

        foreach (var soloFoto in new[] { false, true })
        {
            var r = await Manejador(db).Handle(new CalculateDailyResidualCommand(Ahora.Date.AddDays(dias), soloFoto), CancellationToken.None);
            r.ErrorCode.Should().Be(codigo);
        }

        db.DailyResidualEarnings.Should().BeEmpty();
        db.CommissionPeriodRuns.Should().BeEmpty();
        db.DailyPointsSnapshots.Select(s => s.SnapshotDate).Should().Equal(Ahora.Date.AddDays(-10));
    }

    [Fact]
    public async Task La_foto_de_un_dia_se_reemplaza_y_la_de_hace_mas_de_45_dias_sale()
    {
        await using var db = InMemoryDbHelper.Create();
        var escritor = new DailyPointsSnapshotWriter(db);
        DailyPointsSnapshot Fila(string id, int izquierda) => new() { MemberId = id, LeftLegPoints = izquierda };

        await escritor.WriteAsync(Ahora.AddDays(-45), new[] { Fila("A", 1) });
        await escritor.WriteAsync(Ahora.AddDays(-44), new[] { Fila("A", 2) });
        await escritor.WriteAsync(Ahora, new[] { Fila("A", 3), Fila("B", 3) });
        await escritor.WriteAsync(Ahora, new[] { Fila("A", 4) });

        db.DailyPointsSnapshots.OrderBy(s => s.SnapshotDate).Select(s => new { s.MemberId, s.SnapshotDate, s.LeftLegPoints })
            .ToList().Should().Equal(
                new { MemberId = "A", SnapshotDate = Ahora.Date.AddDays(-44), LeftLegPoints = 2 },
                new { MemberId = "A", SnapshotDate = Ahora.Date, LeftLegPoints = 4 });
    }
}
