using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.Features.Membership.Commands.CancelMembership;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Membership;

public class CancelMembershipHandlerTests
{
    private static readonly DateTime FixedNow = new(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc);

    private static Mock<IDateTimeProvider> DateTimeProvider()
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(FixedNow);
        return m;
    }

    private static async Task<string> SeedMemberWithActiveSubscription(
        MLMConquerorGlobalEdition.Repository.Context.AppDbContext db,
        string memberId,
        string? lastOrderId = null)
    {
        await db.MemberProfiles.AddAsync(new MemberProfile
        {
            MemberId = memberId,
            FirstName = "Test",
            LastName = "User",
            MemberType = MemberType.Ambassador,
            Status = MemberAccountStatus.Active,
            EnrollDate = FixedNow.AddDays(-10),
            Country = "US",
            CreatedBy = "seed",
            LastUpdateDate = FixedNow
        });
        var sub = new MembershipSubscription
        {
            MemberId = memberId,
            MembershipLevelId = 2,
            SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New,
            StartDate = FixedNow.AddDays(-10),
            LastOrderId = lastOrderId,
            IsAutoRenew = true,
            CreatedBy = memberId,
            LastUpdateDate = FixedNow
        };
        await db.MembershipSubscriptions.AddAsync(sub);
        await db.SaveChangesAsync();
        return sub.Id;
    }

    [Fact]
    public async Task Handle_WhenMemberNotFound_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();
        var sponsorBonus = new Mock<ISponsorBonusService>();
        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);

        var result = await handler.Handle(
            new CancelMembershipCommand("NON-EXISTENT", null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MEMBER_NOT_FOUND");
    }

    [Fact]
    public async Task Handle_WhenNoActiveSubscription_ReturnsFailure()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MemberProfiles.AddAsync(new MemberProfile
        {
            MemberId = "AMB-000001",
            FirstName = "Test",
            LastName = "User",
            MemberType = MemberType.Ambassador,
            EnrollDate = FixedNow.AddDays(-10),
            Country = "US",
            CreatedBy = "seed",
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var sponsorBonus = new Mock<ISponsorBonusService>();
        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);

        var result = await handler.Handle(
            new CancelMembershipCommand("AMB-000001", null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("NO_ACTIVE_SUBSCRIPTION");
    }

    [Fact]
    public async Task Handle_WhenScheduledCancellationDateIsFuture_SetsAutoRenewFalseAndCancellationDateButKeepsActive()
    {
        await using var db = InMemoryDbHelper.Create();
        await SeedMemberWithActiveSubscription(db, "AMB-000001");

        var futureDate = FixedNow.AddDays(15);
        var sponsorBonus = new Mock<ISponsorBonusService>();
        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);

        var result = await handler.Handle(
            new CancelMembershipCommand("AMB-000001", "No longer interested", futureDate), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var sub = db.MembershipSubscriptions.First(s => s.MemberId == "AMB-000001");
        sub.SubscriptionStatus.Should().Be(MembershipStatus.Active); // still active
        sub.IsAutoRenew.Should().BeFalse();
        sub.CancellationDate.Should().Be(futureDate);

        // Member should still be active
        var member = db.MemberProfiles.First(m => m.MemberId == "AMB-000001");
        member.Status.Should().Be(MemberAccountStatus.Active);

        // SponsorBonus reversal should NOT be called for scheduled cancellations
        sponsorBonus.Verify(
            s => s.TryReverseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(),
                                   It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WhenImmediateCancellation_SetsStatusCancelledAndMemberInactive()
    {
        await using var db = InMemoryDbHelper.Create();
        await SeedMemberWithActiveSubscription(db, "AMB-000001");

        var sponsorBonus = new Mock<ISponsorBonusService>();
        sponsorBonus.Setup(s => s.TryReverseAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(),
            It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);

        var result = await handler.Handle(
            new CancelMembershipCommand("AMB-000001", "Leaving", null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var sub = db.MembershipSubscriptions.First(s => s.MemberId == "AMB-000001");
        sub.SubscriptionStatus.Should().Be(MembershipStatus.Cancelled);
        sub.EndDate.Should().Be(FixedNow);
        sub.IsAutoRenew.Should().BeFalse();

        var member = db.MemberProfiles.First(m => m.MemberId == "AMB-000001");
        member.Status.Should().Be(MemberAccountStatus.Inactive);

        var statusHistory = db.MemberStatusHistories.FirstOrDefault(h => h.MemberId == "AMB-000001");
        statusHistory.Should().NotBeNull();
        statusHistory!.NewStatus.Should().Be(MemberAccountStatus.Inactive);
    }

    private static async Task SeedSignupOrderWithMemberBonus(
        MLMConquerorGlobalEdition.Repository.Context.AppDbContext db, string orderId, string memberId, DateTime orderDate)
    {
        await db.Orders.AddAsync(new Orders
        {
            Id = orderId,
            MemberId = memberId,
            OrderDate = orderDate,
            Status = OrderStatus.Completed,
            CreatedBy = memberId,
            LastUpdateDate = FixedNow
        });
        await db.CommissionTypes.AddAsync(new MLMConquerorGlobalEdition.Domain.Entities.Commission.CommissionType
        {
            Id = 2, Name = "Member Bonus Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true,
            LevelNo = 3, Amount = 40m, CreatedBy = "seed"
        });
        await db.CommissionEarnings.AddAsync(new MLMConquerorGlobalEdition.Domain.Entities.Commission.CommissionEarning
        {
            BeneficiaryMemberId = "AMB-SPONSOR",
            SourceMemberId = memberId,
            SourceOrderId = orderId,
            CommissionTypeId = 2,
            Amount = 40m,
            Status = CommissionEarningStatus.Pending,
            EarnedDate = orderDate,
            PaymentDate = orderDate.AddDays(4),
            CreatedBy = "seed"
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Handle_WhenSignupChargedWithin14Days_ReversesSignupCommissions()
    {
        await using var db = InMemoryDbHelper.Create();
        await SeedSignupOrderWithMemberBonus(db, "order-001", "AMB-000001", FixedNow.AddDays(-5));
        await SeedMemberWithActiveSubscription(db, "AMB-000001", lastOrderId: "order-001");

        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);
        await handler.Handle(new CancelMembershipCommand("AMB-000001", "Refund request", null), CancellationToken.None);

        var bonus = db.CommissionEarnings.Single();
        bonus.Status.Should().Be(CommissionEarningStatus.Cancelled);
        bonus.Notes.Should().Contain("Refund request");
    }

    [Fact]
    public async Task Handle_WhenSignupChargedMoreThan14DaysAgo_DoesNotReverse()
    {
        await using var db = InMemoryDbHelper.Create();
        await SeedSignupOrderWithMemberBonus(db, "order-002", "AMB-000002", FixedNow.AddDays(-15));
        await SeedMemberWithActiveSubscription(db, "AMB-000002", lastOrderId: "order-002");

        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);
        await handler.Handle(new CancelMembershipCommand("AMB-000002", null, null), CancellationToken.None);

        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Handle_AfterARenewal_StillFindsTheSignupOrder()
    {
        // La renovacion pisa LastOrderId de la suscripcion de alta; el reverso busca el pedido del alta (el primero).
        await using var db = InMemoryDbHelper.Create();
        await SeedSignupOrderWithMemberBonus(db, "order-alta", "AMB-000003", FixedNow.AddDays(-6));
        await db.Orders.AddAsync(new Orders
        {
            Id = "order-cambio", MemberId = "AMB-000003", OrderDate = FixedNow.AddDays(-2),
            Status = OrderStatus.Completed, CreatedBy = "seed", LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();
        await SeedMemberWithActiveSubscription(db, "AMB-000003", lastOrderId: "order-cambio");

        await new CancelMembershipHandler(db, DateTimeProvider().Object)
            .Handle(new CancelMembershipCommand("AMB-000003", null, null), CancellationToken.None);

        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Cancelled);
    }

    [Fact]
    public async Task Handle_WhenCancellationIsScheduledForTheFuture_DoesNotReverseYet()
    {
        await using var db = InMemoryDbHelper.Create();
        await SeedSignupOrderWithMemberBonus(db, "order-004", "AMB-000004", FixedNow.AddDays(-3));
        await SeedMemberWithActiveSubscription(db, "AMB-000004", lastOrderId: "order-004");

        await new CancelMembershipHandler(db, DateTimeProvider().Object)
            .Handle(new CancelMembershipCommand("AMB-000004", null, FixedNow.AddDays(10)), CancellationToken.None);

        db.CommissionEarnings.Single().Status.Should().Be(CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Handle_WhenImmediateCancellationWithUplineStats_ReversesUplinePoints()
    {
        await using var db = InMemoryDbHelper.Create();

        // Sponsor member with stats
        await db.MemberStatistics.AddAsync(new MemberStatisticEntity
        {
            MemberId = "AMB-SPONSOR",
            PersonalPoints = 6,
            EnrollmentPoints = 12,
            EnrollmentTeamSize = 2,
            QualifiedSponsoredMembers = 2,
            CreatedBy = "seed"
        });

        // New member being cancelled
        await db.MemberStatistics.AddAsync(new MemberStatisticEntity
        {
            MemberId = "AMB-000001",
            PersonalPoints = 6,
            EnrollmentPoints = 0,
            EnrollmentTeamSize = 0,
            QualifiedSponsoredMembers = 0,
            CreatedBy = "seed"
        });

        // Genealogy node showing sponsor relationship. Plan Q (Bloque 4): la linea sube nodo a nodo, asi que el patrocinador
        // tiene su nodo (como en la base: todo ascendiente tiene el suyo).
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId = "AMB-SPONSOR",
            HierarchyPath = "/AMB-SPONSOR/",
            Node = HierarchyId.Parse("/1/"),
            CreatedBy = "seed",
            LastUpdateDate = FixedNow
        });
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId = "AMB-000001",
            ParentMemberId = "AMB-SPONSOR",
            HierarchyPath = "/AMB-SPONSOR/AMB-000001",
            Node = HierarchyId.Parse("/1/1/"),
            CreatedBy = "seed",
            LastUpdateDate = FixedNow
        });

        await SeedMemberWithActiveSubscription(db, "AMB-000001");
        // Plan Q (DQ16): lo que aporta la suscripcion activa (lo guarda el interceptor al activarla; aqui, a mano).
        var sus = db.MembershipSubscriptions.Single(s => s.MemberId == "AMB-000001");
        sus.DualTeamContribution = 6;
        sus.EnrollmentContribution = 6;
        await db.SaveChangesAsync();

        var sponsorBonus = new Mock<ISponsorBonusService>();
        sponsorBonus.Setup(s => s.TryReverseAsync(
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(),
            It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new CancelMembershipHandler(db, DateTimeProvider().Object);
        await handler.Handle(new CancelMembershipCommand("AMB-000001", null, null), CancellationToken.None);
        // Plan Q (DQ16): la resta de la linea de patrocinio llega por la cola de estadisticas.
        await new MLMConquerorGlobalEdition.Repository.Jobs.ApplyMemberStatisticDeltasJob(
            db, DateTimeProvider().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MLMConquerorGlobalEdition.Repository.Jobs.ApplyMemberStatisticDeltasJob>.Instance)
            .ExecuteAsync();

        // Cancelled member's points zeroed
        var memberStat = db.MemberStatistics.First(s => s.MemberId == "AMB-000001");
        memberStat.PersonalPoints.Should().Be(0);
        // Plan Q (DQ16): y restados de las piernas del binario por la cola de piernas.
        db.DualLegDeltas.Where(d => d.StartMemberId == "AMB-000001" && d.OwnChange).Sum(d => d.Points).Should().Be(-6m);

        // Sponsor stats decremented
        var sponsorStat = db.MemberStatistics.First(s => s.MemberId == "AMB-SPONSOR");
        sponsorStat.EnrollmentPoints.Should().Be(6);      // 12 - 6
        sponsorStat.EnrollmentTeamSize.Should().Be(1);    // 2 - 1
        sponsorStat.QualifiedSponsoredMembers.Should().Be(1); // 2 - 1 (direct sponsor)
    }
}
