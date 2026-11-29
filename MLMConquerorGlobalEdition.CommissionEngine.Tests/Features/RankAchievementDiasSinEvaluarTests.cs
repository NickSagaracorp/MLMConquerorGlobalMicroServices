using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Constants;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Un dia en que el sistema no evaluo el Rank Achievement (el job nocturno no corrio) ya no corta todas las rachas: se
/// recupera con la foto diaria de ese dia si existe y, si no, es neutro (ni corta ni cuenta).
/// </summary>
public class RankAchievementDiasSinEvaluarTests
{
    private static readonly DateTime Dia1 = new(2026, 11, 2);

    private static EvaluateRankAchievementsHandler Manejador(AppDbContext db, DateTime ahora)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(d => d.Now).Returns(ahora.AddHours(2));
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("system");
        return new(db, reloj.Object, usuario.Object,
            new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db)));
    }

    /// <summary>Silver: 18 de ET, un dia, $100. Gold: 30 de ET, 3 dias seguidos, $300 (topes al 100 %).</summary>
    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        void Rango(int id, string nombre, int orden, int et, int dias, decimal bono)
        {
            db.RankDefinitions.Add(new RankDefinition { Id = id, Name = nombre, SortOrder = orden, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
            db.RankRequirements.Add(new RankRequirement
            {
                RankDefinitionId = id, LevelNo = 1, PersonalPoints = 1, ExternalMembers = 0, SalesVolume = 0, EnrollmentTeam = et, MaxEnrollmentTeamPointsPerBranch = 1.0,
                LifetimeHoldingDuration = dias, RankBonus = bono, RankDescription = nombre, CurrentRankDescription = nombre, CreatedBy = "t",
            });
            db.CommissionTypes.Add(new CommissionType
            {
                Id = RankAchievementBonus.FirstTypeId + orden - 1, Name = $"RAB {nombre}", CommissionCategoryId = RankAchievementBonus.CategoryId,
                LifeTimeRank = orden, IsActive = true, CreatedBy = "t",
            });
        }
        Rango(1, "Silver", 1, 18, 0, 100m);
        Rango(2, "Gold", 2, 30, 3, 300m);
        db.Products.Add(new Product { Id = "elite", Name = "Elite", Description = "E", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m, QualificationPoins = 6, IsActive = true, CreatedBy = "t" });
        foreach (var (id, sp) in new[] { ("A", (string?)null), ("B", "A"), ("C", "A") })
        {
            db.MemberProfiles.Add(new MemberProfile
            {
                UserId = Guid.NewGuid(), MemberId = id, FirstName = id, LastName = "T", Country = "US", SponsorMemberId = sp,
                MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Active, EnrollDate = Dia1.AddMonths(-3), CreatedBy = "t",
            });
            db.Orders.Add(new Orders { Id = $"o-{id}", MemberId = id, TotalAmount = 99m, Status = OrderStatus.Completed, OrderDate = Dia1, CreatedBy = "t" });
            db.OrderDetails.Add(new OrderDetail { OrderId = $"o-{id}", ProductId = "elite", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
            db.MembershipSubscriptions.Add(new MembershipSubscription
            {
                MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active, StartDate = Dia1, LastOrderId = $"o-{id}", CreatedBy = "t",
            });
        }
        db.GenealogyTree.AddRange(
            new GenealogyEntity { MemberId = "B", ParentMemberId = "A", HierarchyPath = "/A/B/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "C", ParentMemberId = "A", HierarchyPath = "/A/C/", Level = 1, CreatedBy = "t" });
        db.MemberStatistics.AddRange(
            new MemberStatisticEntity { MemberId = "A", PersonalPoints = 6, EnrollmentPoints = 42 },
            new MemberStatisticEntity { MemberId = "B", PersonalPoints = 6, EnrollmentPoints = 30 },
            new MemberStatisticEntity { MemberId = "C", PersonalPoints = 6, EnrollmentPoints = 6 });
        // Silver ya logrado: solo se sigue la racha de Gold (ET 36).
        db.MemberRankAchievementStates.Add(new MemberRankAchievementState { MemberId = "A", HighestAwardedSortOrder = 1, CreatedBy = "t" });
        await db.SaveChangesAsync();
        foreach (var st in db.MemberStatistics) st.PersonalPoints = 6;
        await db.SaveChangesAsync();
        return db;
    }

    /// <summary>La foto diaria de A y sus ramas un dia pasado, con la rama B de <paramref name="ramaB"/> puntos.</summary>
    private static async Task FotoAsync(AppDbContext db, DateTime dia, int ramaB)
    {
        DailyPointsSnapshot Fila(string id, string? sponsor, int ep) => new()
        {
            SnapshotDate = dia, MemberId = id, MemberType = MemberType.Ambassador, AccountStatus = MemberAccountStatus.Active,
            MeetsGate = true, PersonalCustomerPoints = 18, PersonalPoints = 6, EnrollmentPoints = ep, EnrollmentSponsorId = sponsor,
        };
        db.DailyPointsSnapshots.AddRange(Fila("A", null, ramaB + 6), Fila("B", "A", ramaB), Fila("C", "A", 6));
        await db.SaveChangesAsync();
    }

    private static async Task<Repository.Context.AppDbContext> CerrarAsync(AppDbContext db, DateTime dia)
    {
        var r = await Manejador(db, dia).Handle(new EvaluateRankAchievementsCommand(dia), CancellationToken.None);
        r.IsSuccess.Should().BeTrue(r.ErrorCode);
        return db;
    }

    private static List<decimal> Bonos(AppDbContext db) =>
        db.CommissionEarnings.Where(e => e.BeneficiaryMemberId == "A").Select(e => e.Amount).ToList();

    [Fact]
    public async Task Cada_dia_evaluado_deja_su_marca()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1);

        db.CommissionPeriodRuns.Single().Should().Match<CommissionPeriodRun>(m =>
            m.Bonus == CommissionPeriodRun.RankAchievement && m.PeriodStart == Dia1);
    }

    [Fact]
    public async Task Un_dia_sin_evaluar_y_sin_foto_no_corta_la_racha_ni_cuenta_como_dia()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1);
        await CerrarAsync(db, Dia1.AddDays(1));
        // Dia 3: el job no corrio y no hay foto.
        await CerrarAsync(db, Dia1.AddDays(3));

        Bonos(db).Should().Equal(new[] { 300m }, "tres dias calificando (1, 2 y 4); el dia 3 no corta la racha");
    }

    [Fact]
    public async Task El_dia_neutro_no_regala_dias()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1);
        // Dias 2 y 3 sin evaluar ni foto.
        await CerrarAsync(db, Dia1.AddDays(3));

        Bonos(db).Should().BeEmpty("solo hay dos dias calificados de verdad (1 y 4)");
        var racha = db.MemberRankStreaks.Single();
        (racha.LastQualifiedDate - racha.StreakStart).Days.Should().Be(1);
        racha.LastQualifiedDate.Should().Be(Dia1.AddDays(3));
    }

    [Fact]
    public async Task Un_dia_sin_evaluar_con_foto_se_evalua_con_la_foto_de_ese_dia()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1);
        await FotoAsync(db, Dia1.AddDays(1), ramaB: 30);   // ese dia calificaba Gold
        await CerrarAsync(db, Dia1.AddDays(2));

        Bonos(db).Should().Equal(300m);
        db.CommissionEarnings.Single().PeriodDate.Should().Be(Dia1.AddDays(2));
        db.CommissionPeriodRuns.Select(m => m.PeriodStart).Should().BeEquivalentTo(new[] { Dia1, Dia1.AddDays(1), Dia1.AddDays(2) });
    }

    [Fact]
    public async Task Si_la_foto_del_dia_perdido_dice_que_no_calificaba_la_racha_se_corta()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1);
        await CerrarAsync(db, Dia1.AddDays(1));
        await FotoAsync(db, Dia1.AddDays(2), ramaB: 12);   // ese dia no llegaba a Gold
        await CerrarAsync(db, Dia1.AddDays(3));

        Bonos(db).Should().BeEmpty();
        db.MemberRankStreaks.Single().StreakStart.Should().Be(Dia1.AddDays(3));
    }

    [Fact]
    public async Task No_se_evalua_un_dia_anterior_a_uno_ya_evaluado()
    {
        await using var db = await EscenarioAsync();
        await CerrarAsync(db, Dia1.AddDays(1));

        var r = await Manejador(db, Dia1).Handle(new EvaluateRankAchievementsCommand(Dia1), CancellationToken.None);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("DAY_ALREADY_SUPERSEDED");
    }
}
