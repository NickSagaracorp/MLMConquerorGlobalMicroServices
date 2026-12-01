using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.Repository.Seeders;

public static class RootAmbassadorSeeder
{
    /// <summary>MemberId de la raiz corporativa. El alta sin patrocinador cuelga de ella si no se configura otra (SignupSponsor).</summary>
    public const string RootMemberCode = "ROOT001";

    public static async Task SeedAsync(
        AppDbContext db,
        UserManager<ApplicationUser> userManager,
        IConfiguration configuration,
        ILogger logger)
    {
        // Idempotent — if root already exists, skip entirely
        if (await db.MemberProfiles.AnyAsync(m => m.MemberId == RootMemberCode))
        {
            logger.LogDebug("Root ambassador already exists. Skipping seed.");
            return;
        }

        var cfg = configuration.GetSection("RootAmbassador");

        // El appsettings rastreado trae "REPLACE_WITH_ENV_VAR_..." como marcador para que el
        // valor real llegue por entorno. Al no ser nulo, el ?? de abajo nunca se aplicaba y el
        // embajador raiz se habria sembrado con esa cadena literal como correo. Tratar el
        // marcador como "sin configurar" hace que el valor por defecto sirva de verdad.
        var configuredEmail = cfg["Email"];
        if (string.IsNullOrWhiteSpace(configuredEmail) || configuredEmail.StartsWith("REPLACE_WITH_"))
            configuredEmail = null;

        // test.sagaramediagroup.com: dominio de pruebas propio; en desarrollo los codigos de
        // verificacion se leen en MailHog, sin buzones publicos como yopmail.
        var email     = configuredEmail ?? "root@test.sagaramediagroup.com";
        var firstName = cfg["FirstName"] ?? "Corporate";
        var lastName  = cfg["LastName"]  ?? "Root";
        // La contrasena llega del secreto signupapi (RootAmbassador__Password); vacia es lo mismo
        // que no configurada: nunca se siembra la cuenta raiz sin contrasena.
        var password  = cfg["Password"];
        if (string.IsNullOrWhiteSpace(password) || password.StartsWith("REPLACE_WITH_"))
            throw new InvalidOperationException(
                "RootAmbassador:Password no esta configurada (secreto signupapi o variable de entorno RootAmbassador__Password).");

        var now = HoraNuevaYork.Ahora;

        var member = new MemberProfile
        {
            UserId          = Guid.NewGuid(),
            MemberId        = RootMemberCode,
            FirstName       = firstName,
            LastName        = lastName,
            DateOfBirth     = new DateTime(1980, 1, 1),
            MemberType      = MemberType.Ambassador,
            Status          = MemberAccountStatus.Active,
            EnrollDate      = now,
            SponsorMemberId = null,
            CreatedBy       = "SYSTEM",
            CreationDate    = now,
            LastUpdateDate  = now
        };

        var genealogy = new GenealogyEntity
        {
            MemberId       = RootMemberCode,
            ParentMemberId = null,
            Node           = await GenealogyNodes.NextChildAsync(db, null),
            HierarchyPath  = $"/{RootMemberCode}/",
            Level          = 0,
            CreatedBy      = "SYSTEM",
            CreationDate   = now,
            LastUpdateDate = now
        };

        // La raiz la construye DualTeamNodes (clave compacta con ordinal propio).
        var dualTeam = await DualTeamNodes.RootAsync(db, RootMemberCode, now, "SYSTEM");

        var topLevel = await db.MembershipLevels
            .Where(l => l.IsActive)
            .OrderByDescending(l => l.SortOrder)
            .FirstOrDefaultAsync();

        MembershipSubscription? subscription = null;
        if (topLevel is not null)
        {
            subscription = new MembershipSubscription
            {
                Id                 = Guid.NewGuid().ToString(),
                MemberId           = RootMemberCode,
                MembershipLevelId  = topLevel.Id,
                ChangeReason       = SubscriptionChangeReason.New,
                SubscriptionStatus = MembershipStatus.Active,
                StartDate          = now,
                IsFree             = true,
                IsAutoRenew        = false,
                CreatedBy          = "SYSTEM",
                CreationDate       = now,
                LastUpdateDate     = now
            };
        }

        await db.MemberProfiles.AddAsync(member);
        await db.GenealogyTree.AddAsync(genealogy);
        await db.DualTeamTree.AddAsync(dualTeam);
        if (subscription is not null)
            await db.MembershipSubscriptions.AddAsync(subscription);
        await db.SaveChangesAsync();

        var appUser = new ApplicationUser
        {
            Id                 = Guid.NewGuid().ToString(),
            UserName           = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email              = email,
            NormalizedEmail    = email.ToUpperInvariant(),
            EmailConfirmed     = true,
            MemberProfileId    = RootMemberCode,
            IsActive           = true,
            CreationDate       = now,
            CreatedBy          = "SYSTEM"
        };

        var createResult = await userManager.CreateAsync(appUser, password);
        if (!createResult.Succeeded)
        {
            logger.LogError("Failed to create root ambassador user: {Errors}",
                string.Join(", ", createResult.Errors.Select(e => e.Description)));
            return;
        }

        // Assign both SuperAdmin and Ambassador roles
        await userManager.AddToRolesAsync(appUser, ["SuperAdmin", "Ambassador"]);

        logger.LogInformation("Root ambassador '{Email}' seeded successfully.", email);
    }
}
