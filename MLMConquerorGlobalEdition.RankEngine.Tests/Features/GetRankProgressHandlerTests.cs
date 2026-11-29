using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.RankEngine.Features.GetRankProgress;
using MLMConquerorGlobalEdition.RankEngine.Services;
using MLMConquerorGlobalEdition.RankEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Features;

/// <summary>
/// La barra de progreso usa la regla unica: el rango actual de RangoActual, el que persigue de RangoActual.Persigue y
/// los puntos elegibles de RankCaps (no la pierna menor × 2 ni el siguiente del rango de por vida).
/// </summary>
public class GetRankProgressHandlerTests
{
    private static readonly DateTime FixedNow = new(2026, 4, 1, 0, 0, 0);

    private static Mock<IDateTimeProvider> BuildClock() =>
        new Mock<IDateTimeProvider>().Also(m => m.Setup(d => d.Now).Returns(FixedNow));

    private static GetRankProgressHandler Handler(AppDbContext db) => new(db, BuildClock().Object,
        new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db)));

    private static MemberProfile BuildMember(string memberId) => new()
    {
        MemberId       = memberId,
        FirstName      = "Test",
        LastName       = "User",
        MemberType     = MemberType.Ambassador,
        EnrollDate     = FixedNow.AddMonths(-6),
        Country        = "US",
        CreatedBy      = "seed",
        LastUpdateDate = FixedNow
    };

    /// <summary>Rango con solo Dual Team: TP con tope 0,5 por pierna, sin puntos personales.</summary>
    private static RankDefinition BuildRank(int id, int sortOrder, int teamPoints = 0) => new()
    {
        Id           = id,
        Name         = $"Rank-{sortOrder}",
        SortOrder    = sortOrder,
        Status       = RankDefinitionStatus.Active,
        CreatedBy    = "seed",
        CreationDate = FixedNow,
        Requirements = new List<RankRequirement>
        {
            new()
            {
                Id                     = id * 100,
                RankDefinitionId       = id,
                LevelNo                = 0,
                TeamPoints             = teamPoints,
                MaxTeamPointsPerBranch = 0.5,
                ExternalMembers        = 0,
                CreatedBy              = "seed",
                CreationDate           = FixedNow
            }
        }
    };

    private static MemberRankHistory BuildHistory(string memberId, int rankId) => new()
    {
        MemberId         = memberId,
        RankDefinitionId = rankId,
        AchievedAt       = FixedNow.AddMonths(-1),
        CreatedBy        = "seed",
        CreationDate     = FixedNow.AddMonths(-1),
        LastUpdateDate   = FixedNow.AddMonths(-1)
    };

    private static void Piernas(AppDbContext db, string memberId, decimal izq, decimal der) =>
        db.DualTeamTree.Add(new DualTeamEntity
        {
            MemberId = memberId, LeftLegPoints = izq, RightLegPoints = der,
            CreatedBy = "seed", CreationDate = FixedNow, LastUpdateDate = FixedNow
        });

    /// <summary>Puerta universal por el camino de 12 PCP sin patrocinados (la regla lee GlobalParameters o sus defectos).</summary>
    private static void Puerta(AppDbContext db, string memberId)
    {
        db.Products.Add(new Domain.Entities.Orders.Product
        {
            Id = "p12", Name = "P", Description = "P", ImageUrl = "", MonthlyFee = 0m, SetupFee = 0m, QualificationPoins = 12, IsActive = true, CreatedBy = "t"
        });
        db.Orders.Add(new Domain.Entities.Orders.Orders { Id = "o1", MemberId = memberId, TotalAmount = 1, CreatedBy = "t" });
        db.OrderDetails.Add(new Domain.Entities.Orders.OrderDetail { OrderId = "o1", ProductId = "p12", Quantity = 1, CreatedBy = "t" });
        db.MembershipSubscriptions.Add(new Domain.Entities.Membership.MembershipSubscription
        {
            MemberId = memberId, MembershipLevelId = 1, SubscriptionStatus = Domain.Entities.Membership.MembershipStatus.Active,
            LastOrderId = "o1", CreatedBy = "t"
        });
    }

    [Fact]
    public async Task Handle_WhenMemberNotFound_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();

        var result = await Handler(db).Handle(new GetRankProgressQuery("AMB-GHOST"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MEMBER_NOT_FOUND");
    }

    [Fact]
    public async Task Sin_calificar_ningun_rango_persigue_el_mas_bajo()
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(BuildMember("AMB-001"));
        db.RankDefinitions.AddRange(BuildRank(1, 1, 100), BuildRank(2, 2, 400));
        await db.SaveChangesAsync();

        var result = await Handler(db).Handle(new GetRankProgressQuery("AMB-001"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CurrentRank.Should().BeNull();
        result.Value.NextRank!.SortOrder.Should().Be(1);
        result.Value.ProgressToNextRank!.Qualifies.Should().BeFalse();
    }

    [Fact]
    public async Task Mide_contra_el_que_persigue_por_el_rango_calificado_y_no_por_el_de_por_vida()
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(BuildMember("AMB-001"));
        db.RankDefinitions.AddRange(BuildRank(1, 1, 100), BuildRank(2, 2, 400), BuildRank(3, 3, 1000));
        Puerta(db, "AMB-001");
        Piernas(db, "AMB-001", 60, 60);           // califica Rank-1 (100), no Rank-2
        await db.SaveChangesAsync();
        db.MemberRankHistories.Add(BuildHistory("AMB-001", 2)); // de por vida Rank-2
        await db.SaveChangesAsync();

        var result = await Handler(db).Handle(new GetRankProgressQuery("AMB-001"), CancellationToken.None);

        result.Value!.LifetimeRank!.SortOrder.Should().Be(2);
        result.Value.CurrentRank!.SortOrder.Should().Be(1);
        result.Value.NextRank!.SortOrder.Should().Be(2, "persigue el siguiente del que califica hoy");
    }

    [Fact]
    public async Task En_el_tope_no_hay_siguiente()
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(BuildMember("AMB-001"));
        db.RankDefinitions.Add(BuildRank(1, 1, 100));
        Puerta(db, "AMB-001");
        Piernas(db, "AMB-001", 60, 60);
        await db.SaveChangesAsync();

        var result = await Handler(db).Handle(new GetRankProgressQuery("AMB-001"), CancellationToken.None);

        result.Value!.CurrentRank!.SortOrder.Should().Be(1);
        result.Value.NextRank.Should().BeNull();
        result.Value.ProgressToNextRank.Should().BeNull();
    }

    [Fact]
    public async Task Los_puntos_de_equipo_que_cuentan_llevan_el_tope_por_pierna()
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(BuildMember("AMB-001"));
        db.RankDefinitions.Add(BuildRank(1, 1, 400));   // tope 200 por pierna
        Piernas(db, "AMB-001", 300, 100);
        await db.SaveChangesAsync();

        var result = await Handler(db).Handle(new GetRankProgressQuery("AMB-001"), CancellationToken.None);

        result.Value!.CurrentMetrics.LeftLegPoints.Should().Be(300);
        result.Value.CurrentMetrics.RightLegPoints.Should().Be(100);
        result.Value.CurrentMetrics.QualifyingTeamPoints.Should().Be(300, "200 (tope) + 100; antes daba la menor × 2 = 200");
        result.Value.ProgressToNextRank!.TeamPointsPercent.Should().Be(75);
    }
}

// Helper extension to allow .Also(configure) inline for Mock setup
internal static class MockExtensions
{
    internal static T Also<T>(this T obj, Action<T> configure)
    {
        configure(obj);
        return obj;
    }
}
