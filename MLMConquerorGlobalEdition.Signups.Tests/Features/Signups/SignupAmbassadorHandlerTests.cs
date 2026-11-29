using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Domain.Exceptions;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupAmbassador;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

public class SignupAmbassadorHandlerTests
{
    private static readonly DateTime FixedNow = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Mock<IDateTimeProvider> BuildClock()
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(d => d.Now).Returns(FixedNow);
        return m;
    }

    private static Mock<IPushNotificationService> BuildPush()
    {
        var m = new Mock<IPushNotificationService>();
        m.Setup(p => p.SendAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return m;
    }

    private static Mock<IEncryptionService> BuildEncryption()
    {
        var m = new Mock<IEncryptionService>();
        m.Setup(e => e.Encrypt(It.IsAny<string>())).Returns<string>(s => "ENC:" + s);
        m.Setup(e => e.Decrypt(It.IsAny<string>())).Returns<string>(s => s.Replace("ENC:", ""));
        return m;
    }

    private static Mock<UserManager<ApplicationUser>> BuildUserManager(bool emailTaken = false)
    {
        var mgr = UserManagerHelper.Create();
        mgr.Setup(u => u.FindByEmailAsync(It.IsAny<string>()))
            .ReturnsAsync(emailTaken ? new ApplicationUser { Email = "taken@example.com" } : null);
        mgr.Setup(u => u.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
            .ReturnsAsync(IdentityResult.Success);
        mgr.Setup(u => u.AddToRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
            .ReturnsAsync(IdentityResult.Success);
        return mgr;
    }

    private static SignupAmbassadorHandler BuildHandler(
        MLMConquerorGlobalEdition.Repository.Context.AppDbContext db,
        Mock<UserManager<ApplicationUser>>? userMgr = null,
        Mock<IPushNotificationService>? push = null,
        Mock<IEncryptionService>? encryption = null)
    {
        // Sin patrocinador el alta cuelga del miembro corporativo (decision de Nick): se siembra en cada prueba.
        RaizCorporativaDePrueba.Sembrar(db);
        return new(db,
            BuildClock().Object,
            (userMgr ?? BuildUserManager()).Object,
            (push ?? BuildPush()).Object,
            (encryption ?? BuildEncryption()).Object);
    }

    private static AmbassadorSignupRequest BuildRequest(
        string email              = "new.ambassador@example.com",
        string? sponsorSlug       = null,
        string? slug              = "mysite",
        int membershipLevelId     = 1) => new()
    {
        SponsorReplicateSite = sponsorSlug,
        FirstName            = "Carlos",
        LastName             = "Rivera",
        DateOfBirth          = new DateTime(1990, 6, 15),
        Email                = email,
        Password             = "SecurePass!1",
        ConfirmPassword      = "SecurePass!1",
        Phone                = "+1-555-0100",
        WhatsApp             = "+1-555-0100",
        Country              = "US",
        State                = "FL",
        City                 = "Miami",
        Address              = "123 Ocean Drive",
        ZipCode              = "33139",
        BusinessName         = "Rivera Group",
        ShowBusinessName     = true,
        ReplicateSiteSlug    = slug,
        MembershipLevelId    = membershipLevelId
    };

    private static MembershipLevel BuildLevel(int id = 1) => new()
    {
        Id           = id,
        Name         = "Ambassador Basic",
        Description  = "Entry level ambassador tier",
        Price        = 80,
        RenewalPrice = 80,
        IsActive     = true,
        IsFree       = false,
        IsAutoRenew  = true,
        SortOrder   = 1,
        CreatedBy   = "seed",
        CreationDate = FixedNow
    };

    private static MemberProfile BuildSponsor(string memberId = "AMB-000001", string slug = "maria-site") => new()
    {
        MemberId          = memberId,
        FirstName         = "Maria",
        LastName          = "Gomez",
        Email             = "maria@example.com",
        MemberType        = MemberType.Ambassador,
        Status            = MemberAccountStatus.Active,
        ReplicateSiteSlug = slug,
        EnrollDate        = FixedNow.AddMonths(-6),
        Country           = "US",
        CreatedBy         = "seed",
        LastUpdateDate    = FixedNow
    };

    // ─── Validation: age ────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenApplicantIsUnder18_ReturnsUnderage()
    {
        await using var db  = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var req     = BuildRequest();
        req.DateOfBirth = FixedNow.AddYears(-17); // only 17 years old
        var handler = BuildHandler(db);

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("UNDERAGE");
    }

    [Fact]
    public async Task Handle_WhenApplicantTurns18Today_Succeeds()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var req = BuildRequest(slug: "exactly18");
        // Born exactly 18 years ago today — just barely qualifies
        req.DateOfBirth = FixedNow.AddYears(-18);
        var handler = BuildHandler(db);

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ─── Validation: email ───────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenEmailAlreadyTaken_ReturnsEmailTaken()
    {
        await using var db  = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var mgr     = BuildUserManager(emailTaken: true);
        var handler = BuildHandler(db, userMgr: mgr);

        var result = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("EMAIL_TAKEN");
    }

    // ─── Validation: slug ────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenSlugAlreadyTaken_ThrowsDuplicateReplicateSiteException()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var existing = BuildSponsor();
        existing.ReplicateSiteSlug = "mysite";
        await db.MemberProfiles.AddAsync(existing);
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);

        var act = () => handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(slug: "mysite")), CancellationToken.None);

        await act.Should().ThrowAsync<DuplicateReplicateSiteException>();
    }

    [Fact]
    public async Task Handle_WhenSlugIsNull_SkipsSlugValidation()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var req = BuildRequest(slug: null);

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ─── Validation: sponsor ─────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenSponsorSlugNotFound_ReturnsSponsorNotFound()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var req = BuildRequest(sponsorSlug: "nonexistent-site", slug: "newsite");

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPONSOR_NOT_FOUND");
    }

    [Fact]
    public async Task Handle_WhenSponsorIsInactive_ReturnsSponsorNotFound()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var sponsor = BuildSponsor("AMB-000001", "inactive-site");
        sponsor.Status = MemberAccountStatus.Suspended;
        await db.MemberProfiles.AddAsync(sponsor);
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var req = BuildRequest(sponsorSlug: "inactive-site", slug: "newsite2");

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("SPONSOR_NOT_FOUND");
    }

    [Fact]
    public async Task Handle_WhenSponsorSlugIsNull_SkipsSponsorValidation()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var req = BuildRequest(sponsorSlug: null, slug: "noparent");

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ─── Validation: membership level ────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenMembershipLevelNotFound_ReturnsMembershipLevelNotFound()
    {
        await using var db = InMemoryDbHelper.Create();
        // No level seeded

        var handler = BuildHandler(db);

        var result = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(membershipLevelId: 99)), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MEMBERSHIP_LEVEL_NOT_FOUND");
    }

    [Fact]
    public async Task Handle_WhenMembershipLevelIsInactive_ReturnsMembershipLevelNotFound()
    {
        await using var db = InMemoryDbHelper.Create();
        var level = BuildLevel();
        level.IsActive = false;
        await db.MembershipLevels.AddAsync(level);
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);

        var result = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("MEMBERSHIP_LEVEL_NOT_FOUND");
    }

    // ─── Happy path: DB records ───────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenValid_CreatesMemberProfileWithAmbassadorType()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstOrDefaultAsync(m => m.MemberId == result.Value!.MemberId);
        member.Should().NotBeNull();
        member!.MemberType.Should().Be(MemberType.Ambassador);
        member.Status.Should().Be(MemberAccountStatus.Pending);
        member.Email.Should().Be("new.ambassador@example.com");
    }

    [Fact]
    public async Task Handle_WhenValid_CreatesPendingOrder()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == result.Value!.SignupId);
        order.Should().NotBeNull();
        order!.Status.Should().Be(OrderStatus.Pending);
        order.TotalAmount.Should().Be(0);
        order.MemberId.Should().Be(result.Value!.MemberId);
    }

    [Fact]
    public async Task Handle_WhenValid_CreatesPendingMembershipSubscription()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var sub = await db.MembershipSubscriptions
            .FirstOrDefaultAsync(s => s.MemberId == result.Value!.MemberId);
        sub.Should().NotBeNull();
        sub!.SubscriptionStatus.Should().Be(MembershipStatus.Pending);
        sub.MembershipLevelId.Should().Be(1);
        sub.ChangeReason.Should().Be(SubscriptionChangeReason.New);
    }

    [Fact]
    public async Task Handle_WhenValid_CreatesGenealogyNodeWithCorrectPath()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var node = await db.GenealogyTree
            .FirstOrDefaultAsync(g => g.MemberId == result.Value!.MemberId);
        node.Should().NotBeNull();
        node!.ParentMemberId.Should().Be(RaizCorporativaDePrueba.MemberId, "sin patrocinador cuelga del corporativo");
        node.HierarchyPath.Should().Contain(result.Value!.MemberId);
        node.Level.Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenValidWithSponsor_CreatesGenealogyNodeUnderSponsor()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var sponsor = BuildSponsor("AMB-000001", "maria-site");
        await db.MemberProfiles.AddAsync(sponsor);
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId      = "AMB-000001",
            HierarchyPath = "/AMB-000001/",
            Node          = HierarchyId.Parse("/1/"), // Plan M: sin Node el alta falla cerrado (I4)
            Level         = 1,
            CreatedBy     = "seed",
            CreationDate  = FixedNow,
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "maria-site", slug: "childsite")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var node = await db.GenealogyTree
            .FirstOrDefaultAsync(g => g.MemberId == result.Value!.MemberId);
        node.Should().NotBeNull();
        node!.ParentMemberId.Should().Be("AMB-000001");
        node.HierarchyPath.Should().StartWith("/AMB-000001/");
        node.Level.Should().Be(2);
    }

    [Fact]
    public async Task Handle_WhenValidWithSponsor_DoesNotQueueRankEvaluationBeforePayment()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var sponsor = BuildSponsor("AMB-000001", "maria-site");
        await db.MemberProfiles.AddAsync(sponsor);
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId      = "AMB-000001",
            HierarchyPath = "/AMB-000001/",
            Node          = HierarchyId.Parse("/1/"), // Plan M: sin Node el alta falla cerrado (I4)
            Level         = 1,
            CreatedBy     = "seed",
            CreationDate  = FixedNow,
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "maria-site", slug: "queuetest")),
            CancellationToken.None);

        var queue = await db.RankEvaluationQueue.ToListAsync();
        queue.Should().BeEmpty("la cola de rango la llena la activacion, con el alta pagada");
    }

    [Fact]
    public async Task Handle_WhenValidWithNoSponsor_DoesNotQueueRankEvaluation()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: null, slug: "noqueue")),
            CancellationToken.None);

        var queue = await db.RankEvaluationQueue.ToListAsync();
        queue.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenValid_ReturnsAmbassadorMemberTypeInResponse()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MemberType.Should().Be("Ambassador");
        result.Value.EnrollDate.Should().Be(FixedNow);
    }

    [Fact]
    public async Task Handle_WhenValid_ReturnsSignupIdThatMatchesPendingOrder()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var orderExists = await db.Orders.AnyAsync(o => o.Id == result.Value!.SignupId);
        orderExists.Should().BeTrue();
    }

    // ─── Identity user ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenIdentityCreateFails_ReturnsIdentityCreateFailed()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var mgr = UserManagerHelper.Create();
        mgr.Setup(u => u.FindByEmailAsync(It.IsAny<string>())).ReturnsAsync((ApplicationUser?)null);
        mgr.Setup(u => u.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError
            {
                Code        = "PasswordTooWeak",
                Description = "Password does not meet complexity requirements."
            }));

        var handler = BuildHandler(db, userMgr: mgr);

        var result = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(slug: "failtest")), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be("IDENTITY_CREATE_FAILED");
    }

    [Fact]
    public async Task Handle_WhenValid_AssignsAmbassadorRole()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var mgr = BuildUserManager();
        var handler = BuildHandler(db, userMgr: mgr);

        await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        mgr.Verify(u => u.AddToRoleAsync(
            It.IsAny<ApplicationUser>(), "Ambassador"), Times.Once);
    }

    // ─── Notifications ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenValidWithSponsor_SendsPushNotificationToUpline()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var sponsor = BuildSponsor("AMB-000001", "maria-site");
        await db.MemberProfiles.AddAsync(sponsor);
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId      = "AMB-000001",
            HierarchyPath = "/AMB-000001/",
            Node          = HierarchyId.Parse("/1/"), // Plan M: sin Node el alta falla cerrado (I4)
            Level         = 1,
            CreatedBy     = "seed",
            CreationDate  = FixedNow,
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var push    = BuildPush();
        var handler = BuildHandler(db, push: push);

        await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "maria-site", slug: "notifytest")),
            CancellationToken.None);

        push.Verify(p => p.SendAsync(
            "AMB-000001",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenValidWithNoSponsor_NotifiesCorporateMember()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var push    = BuildPush();
        var handler = BuildHandler(db, push: push);

        await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: null, slug: "nopush")),
            CancellationToken.None);

        push.Verify(p => p.SendAsync(
            RaizCorporativaDePrueba.MemberId, It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ─── Subscription-level config inherited from membership level ───────────────

    [Fact]
    public async Task Handle_WhenLevelIsFree_SubscriptionIsFreeIsTrue()
    {
        await using var db = InMemoryDbHelper.Create();
        var level = BuildLevel();
        level.IsFree = true;
        await db.MembershipLevels.AddAsync(level);
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var sub = await db.MembershipSubscriptions
            .FirstAsync(s => s.MemberId == result.Value!.MemberId);
        sub.IsFree.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenLevelHasAutoRenew_SubscriptionAutoRenewIsTrue()
    {
        await using var db = InMemoryDbHelper.Create();
        var level = BuildLevel();
        level.IsAutoRenew = true;
        await db.MembershipLevels.AddAsync(level);
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var sub = await db.MembershipSubscriptions
            .FirstAsync(s => s.MemberId == result.Value!.MemberId);
        sub.IsAutoRenew.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WhenValid_OrderLinksToSubscriptionId()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var order = await db.Orders.FirstAsync(o => o.Id == result.Value!.SignupId);
        var sub   = await db.MembershipSubscriptions
            .FirstAsync(s => s.MemberId == result.Value!.MemberId);

        order.MembershipSubscriptionId.Should().Be(sub.Id);
    }

    // ─── SSN encryption ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenCountryIsUS_StoresSsnEncrypted()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var enc     = BuildEncryption();
        var handler = BuildHandler(db, encryption: enc);
        var req     = BuildRequest();
        req.Country = "US";
        req.Ssn     = "123-45-6789";

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstAsync(m => m.MemberId == result.Value!.MemberId);
        member.SsnEncrypted.Should().StartWith("ENC:");
        enc.Verify(e => e.Encrypt("123-45-6789"), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenCountryIsNotUS_SsnEncryptedIsNull()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var enc     = BuildEncryption();
        var handler = BuildHandler(db, encryption: enc);
        var req     = BuildRequest(slug: "mx-site");
        req.Country = "MX";
        req.Ssn     = null;

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstAsync(m => m.MemberId == result.Value!.MemberId);
        member.SsnEncrypted.Should().BeNull();
        enc.Verify(e => e.Encrypt(It.IsAny<string>()), Times.Never);
    }

    // ─── EIN encryption ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenEinProvided_StoresEinEncrypted()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var enc     = BuildEncryption();
        var handler = BuildHandler(db, encryption: enc);
        var req     = BuildRequest();
        req.Country = "US";
        req.Ssn     = "123-45-6789";
        req.Ein     = "12-3456789";

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstAsync(m => m.MemberId == result.Value!.MemberId);
        member.EinEncrypted.Should().Be("ENC:12-3456789");
        enc.Verify(e => e.Encrypt("12-3456789"), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenEinNotProvided_EinEncryptedIsNull()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var enc     = BuildEncryption();
        var handler = BuildHandler(db, encryption: enc);
        var req     = BuildRequest();
        req.Country = "US";
        req.Ssn     = "123-45-6789";
        req.Ein     = null;

        var result = await handler.Handle(new SignupAmbassadorCommand(req), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstAsync(m => m.MemberId == result.Value!.MemberId);
        member.EinEncrypted.Should().BeNull();
        enc.Verify(e => e.Encrypt("12-3456789"), Times.Never);
    }

    // ─── Sponsor lookup by slug ──────────────────────────────────────────────────

    [Fact]
    public async Task Handle_WhenSponsorFoundBySlug_SetsSponsorMemberIdOnProfile()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var sponsor = BuildSponsor("AMB-000099", "pedro-site");
        await db.MemberProfiles.AddAsync(sponsor);
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId       = "AMB-000099",
            HierarchyPath  = "/AMB-000099/", Node = HierarchyId.Parse("/1/"), // Plan M: sin Node el alta falla cerrado (I4)
            Level          = 1,
            CreatedBy      = "seed",
            CreationDate   = FixedNow,
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "pedro-site", slug: "new-amb")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var member = await db.MemberProfiles.FirstAsync(m => m.MemberId == result.Value!.MemberId);
        member.SponsorMemberId.Should().Be("AMB-000099");
    }

    /// <summary>
    /// Sprint-15 Bug D — a sponsor-less ambassador signup must seed a
    /// <see cref="DualTeamEntity"/> root row so the binary tree has a root
    /// to accumulate leg points and so downstream PlaceMember calls can
    /// find it. Previously only <see cref="GenealogyEntity"/> was created
    /// and the binary tree was left empty for the root.
    /// </summary>
    [Fact]
    public async Task Handle_WhenNoSponsor_DoesNotCreateDualTeamRoot()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: null, slug: "root-amb")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var dualNode = await db.DualTeamTree
            .FirstOrDefaultAsync(d => d.MemberId == result.Value!.MemberId);

        // Decision de Nick: sin patrocinador el alta cuelga del miembro corporativo; ya no nace una raiz del
        // binario, se coloca como cualquier alta.
        dualNode.Should().BeNull();
    }

    /// <summary>
    /// Sprint-15 Bug D — companion negative case. When a sponsor IS resolved
    /// we deliberately do NOT auto-create a binary node — placement
    /// (auto or manual) is a separate explicit step and writes the dual-tree
    /// node itself. Re-asserts the existing contract didn't drift.
    /// </summary>
    [Fact]
    public async Task Handle_WhenSponsorResolved_DoesNotCreateDualTeamRow()
    {
        await using var db = InMemoryDbHelper.Create();
        var sponsor = BuildSponsor("AMB-000077", slug: "sponsor-site");
        await db.MemberProfiles.AddAsync(sponsor);
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.GenealogyTree.AddAsync(new GenealogyEntity {
            MemberId = "AMB-000077", HierarchyPath = "/AMB-000077/", Node = HierarchyId.Parse("/1/"), Level = 1, // Plan M: sin Node el alta falla cerrado (I4)
            CreatedBy = "seed", CreationDate = FixedNow, LastUpdateDate = FixedNow });
        await db.SaveChangesAsync();

        var handler = BuildHandler(db);
        var result  = await handler.Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "sponsor-site", slug: "downline-amb")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var dualNode = await db.DualTeamTree
            .FirstOrDefaultAsync(d => d.MemberId == result.Value!.MemberId);

        dualNode.Should().BeNull(
            "a sponsored signup must NOT auto-populate the binary tree — " +
            "PlaceMember is a separate explicit step.");
    }

    [Fact]
    public async Task Handle_ElNodoDelInscritoCuelgaDelNodoDelPatrocinador()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        await db.MemberProfiles.AddAsync(BuildSponsor("AMB-000001", "maria-site"));
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId = "AMB-000001", HierarchyPath = "/AMB-000001/", Level = 1,
            Node = HierarchyId.Parse("/1/"),
            CreatedBy = "seed", CreationDate = FixedNow, LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();

        var result = await BuildHandler(db).Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "maria-site", slug: "nodo-site")), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await db.GenealogyTree.SingleAsync(g => g.MemberId != "AMB-000001" && g.MemberId != RaizCorporativaDePrueba.MemberId)).Node
            .Should().Be(HierarchyId.Parse("/1/1/"));
    }

    // ─── Plan Q (DQ5): la linea de patrocinio hasta GenealogyUpline.EnrollmentLevels ─────────────────────

    [Fact]
    public async Task Handle_ConPatrocinadorA15Niveles_AvisaSoloALos10MasCercanosYNoEncolaAntesDelPago()
    {
        await using var db = InMemoryDbHelper.Create();
        await db.MembershipLevels.AddAsync(BuildLevel());
        var linea = Enumerable.Range(1, 15).Select(i => $"AMB-{i:D6}").ToArray();   // linea[^1] es el patrocinador
        await db.MemberProfiles.AddAsync(BuildSponsor(linea[^1], "maria-site"));
        await db.GenealogyTree.AddAsync(new GenealogyEntity
        {
            MemberId       = linea[^1],
            ParentMemberId = linea[^2],
            HierarchyPath  = "/" + string.Join("/", linea) + "/",
            Node           = HierarchyId.Parse("/" + string.Join("/", Enumerable.Repeat(1, 15)) + "/"),
            Level          = 15,
            CreatedBy      = "seed",
            CreationDate   = FixedNow,
            LastUpdateDate = FixedNow
        });
        await db.SaveChangesAsync();
        var push = BuildPush();

        var r = await BuildHandler(db, push: push).Handle(
            new SignupAmbassadorCommand(BuildRequest(sponsorSlug: "maria-site", slug: "quince")), CancellationToken.None);

        r.IsSuccess.Should().BeTrue(r.Error);
        var esperados = linea[^10..];   // AMB-000006 .. AMB-000015
        (await db.RankEvaluationQueue.Where(q => q.TriggerEvent == RankEvaluationTrigger.Enrollment)
                .Select(q => q.EvaluateMemberId).ToListAsync())
            .Should().BeEmpty("la cola de rango la llena la activacion, con el alta pagada");
        foreach (var id in linea)
            push.Verify(p => p.SendAsync(id, NotificationEvents.DownlineEnrolled, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()), esperados.Contains(id) ? Times.Once() : Times.Never());
    }
}
