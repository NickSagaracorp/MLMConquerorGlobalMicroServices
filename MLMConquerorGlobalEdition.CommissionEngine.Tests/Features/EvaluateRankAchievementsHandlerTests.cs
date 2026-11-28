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
/// Rank Achievement Bonus (plan p. 6, 12 y 16): el rango se logra al calificarlo los dias seguidos de su
/// periodo de calificacion y se paga una vez RankRequirement.RankBonus.
/// </summary>
public class EvaluateRankAchievementsHandlerTests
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

    /// <summary>
    /// Silver: 18 de Enrollment Team, sin periodo, $100. Gold: 30, periodo de 3 dias, $300.
    /// Diamond (SortOrder 10, 2 cuotas): 40, sin periodo, $1.000.
    /// </summary>
    private static void Rangos(AppDbContext db)
    {
        void Rango(int id, string nombre, int orden, int et, int dias, decimal bono)
        {
            db.RankDefinitions.Add(new RankDefinition { Id = id, Name = nombre, SortOrder = orden, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
            db.RankRequirements.Add(new RankRequirement
            {
                RankDefinitionId = id, LevelNo = 1, PersonalPoints = 1, ExternalMembers = 0, SalesVolume = 0,
                EnrollmentTeam = et, MaxEnrollmentTeamPointsPerBranch = 1.0, LifetimeHoldingDuration = dias, RankBonus = bono,
                RankDescription = nombre, CurrentRankDescription = nombre, CreatedBy = "t",
            });
            db.CommissionTypes.Add(new CommissionType
            {
                Id = RankAchievementBonus.FirstTypeId + orden - 1, Name = $"RAB {nombre}", CommissionCategoryId = RankAchievementBonus.CategoryId,
                LifeTimeRank = orden, IsActive = true, CreatedBy = "t",
            });
        }
        Rango(1, "Silver", 1, 18, 0, 100m);
        Rango(2, "Gold", 2, 30, 3, 300m);
        Rango(10, "Diamond", 10, 40, 0, 1000m);
        db.Products.Add(new Product { Id = "elite", Name = "Elite", Description = "E", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m, QualificationPoins = 6, IsActive = true, CreatedBy = "t" });
    }

    private static void Miembro(AppDbContext db, string id, string? patrocinador = null)
    {
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = id, FirstName = id, LastName = "T", Country = "US",
            SponsorMemberId = patrocinador, MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Active,
            EnrollDate = Dia1.AddMonths(-3), CreatedBy = "t",
        });
        db.Orders.Add(new Orders { Id = $"o-{id}", MemberId = id, TotalAmount = 99m, Status = OrderStatus.Completed, OrderDate = Dia1, CreatedBy = "t" });
        db.OrderDetails.Add(new OrderDetail { OrderId = $"o-{id}", ProductId = "elite", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active, StartDate = Dia1,
            LastOrderId = $"o-{id}", CreatedBy = "t",
        });
    }

    /// <summary>A con dos inscritos B y C (todos Elite: cumple la puerta). ET de A = rama B + 6.</summary>
    private static async Task<AppDbContext> EscenarioAsync(int ramaB)
    {
        var db = InMemoryDbHelper.Create();
        Rangos(db);
        Miembro(db, "A"); Miembro(db, "B", "A"); Miembro(db, "C", "A");
        db.GenealogyTree.AddRange(
            new GenealogyEntity { MemberId = "B", ParentMemberId = "A", HierarchyPath = "/A/B/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "C", ParentMemberId = "A", HierarchyPath = "/A/C/", Level = 1, CreatedBy = "t" });
        db.MemberStatistics.AddRange(
            new MemberStatisticEntity { MemberId = "A", PersonalPoints = 6, EnrollmentPoints = ramaB + 12 },
            new MemberStatisticEntity { MemberId = "B", PersonalPoints = 6, EnrollmentPoints = ramaB },
            new MemberStatisticEntity { MemberId = "C", PersonalPoints = 6, EnrollmentPoints = 6 });
        await db.SaveChangesAsync();
        foreach (var st in db.MemberStatistics) st.PersonalPoints = 6;
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task RamaBAsync(AppDbContext db, int puntos)
    {
        db.MemberStatistics.Single(s => s.MemberId == "B").EnrollmentPoints = puntos;
        await db.SaveChangesAsync();
        foreach (var st in db.MemberStatistics) st.PersonalPoints = 6;
        await db.SaveChangesAsync();
    }

    private static async Task CerrarAsync(AppDbContext db, DateTime dia)
    {
        var r = await Manejador(db, dia).Handle(new EvaluateRankAchievementsCommand(dia), CancellationToken.None);
        r.IsSuccess.Should().BeTrue(r.ErrorCode);
    }

    private static List<CommissionEarning> BonosDeA(AppDbContext db) =>
        db.CommissionEarnings.Where(e => e.BeneficiaryMemberId == "A").OrderBy(e => e.PaymentDate).ToList();

    [Fact]
    public async Task Un_rango_sin_periodo_se_logra_el_primer_dia_y_paga_su_monto()
    {
        await using var db = await EscenarioAsync(ramaB: 12); // ET 18 (12 + 6): Silver
        await CerrarAsync(db, Dia1);

        var bono = BonosDeA(db).Single();
        bono.Amount.Should().Be(100m);
        bono.CommissionTypeId.Should().Be(RankAchievementBonus.FirstTypeId);
        bono.PaymentDate.Should().Be(Dia1.AddMonths(1));
        db.MemberRankAchievementStates.Single(s => s.MemberId == "A").HighestAwardedSortOrder.Should().Be(1);
    }

    [Fact]
    public async Task Gold_pide_tres_dias_seguidos()
    {
        await using var db = await EscenarioAsync(ramaB: 30); // ET 36: Silver y Gold
        await CerrarAsync(db, Dia1);
        await CerrarAsync(db, Dia1.AddDays(1));
        BonosDeA(db).Select(e => e.Amount).Should().Equal(100m); // Silver ya; Gold lleva 2 dias

        await CerrarAsync(db, Dia1.AddDays(2));
        BonosDeA(db).Select(e => e.Amount).Should().Equal(100m, 300m);
        db.MemberRankStreaks.Should().BeEmpty("lo logrado ya no lleva racha");
    }

    [Fact]
    public async Task Un_dia_sin_calificar_reinicia_la_cuenta()
    {
        await using var db = await EscenarioAsync(ramaB: 30);
        await CerrarAsync(db, Dia1);
        await CerrarAsync(db, Dia1.AddDays(1));
        await RamaBAsync(db, 12);                 // dia 3: solo Silver, Gold se corta
        await CerrarAsync(db, Dia1.AddDays(2));
        await RamaBAsync(db, 30);
        await CerrarAsync(db, Dia1.AddDays(3));   // vuelve a calificar Gold: dia 1 de una racha nueva
        await CerrarAsync(db, Dia1.AddDays(4));

        BonosDeA(db).Select(e => e.Amount).Should().Equal(100m);
        var racha = db.MemberRankStreaks.Single(s => s.MemberId == "A");
        racha.StreakStart.Should().Be(Dia1.AddDays(3));

        await CerrarAsync(db, Dia1.AddDays(5));
        BonosDeA(db).Select(e => e.Amount).Should().Equal(100m, 300m);
    }

    [Fact]
    public async Task Cerrar_dos_veces_el_mismo_dia_no_paga_dos_veces()
    {
        await using var db = await EscenarioAsync(ramaB: 12);
        await CerrarAsync(db, Dia1);
        await CerrarAsync(db, Dia1);

        BonosDeA(db).Should().ContainSingle();
    }

    [Fact]
    public async Task Lo_logrado_antes_de_encender_el_bono_no_se_paga()
    {
        await using var db = await EscenarioAsync(ramaB: 30);
        db.MemberRankAchievementStates.Add(new MemberRankAchievementState
        {
            MemberId = "A", HighestAwardedSortOrder = 2, IsBaseline = true, CreatedBy = "baseline",
        });
        await db.SaveChangesAsync();

        for (var d = 0; d < 4; d++) await CerrarAsync(db, Dia1.AddDays(d));

        BonosDeA(db).Should().BeEmpty();
    }

    [Fact]
    public async Task Los_rangos_Diamond_se_pagan_en_dos_cuotas_el_dia_10()
    {
        await using var db = await EscenarioAsync(ramaB: 40); // ET 46: Silver, Diamond (Gold pide 3 dias)
        db.MemberRankAchievementStates.Add(new MemberRankAchievementState
        {
            MemberId = "A", HighestAwardedSortOrder = 2, IsBaseline = true, CreatedBy = "baseline",
        });
        await db.SaveChangesAsync();

        await CerrarAsync(db, Dia1);

        var cuotas = BonosDeA(db);
        cuotas.Select(e => e.Amount).Should().Equal(500m, 500m);
        cuotas.Select(e => e.PaymentDate).Should().Equal(new DateTime(2026, 12, 10), new DateTime(2027, 1, 10));
    }
}
