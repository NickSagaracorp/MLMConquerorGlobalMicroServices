using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupMember;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// Cinco altas a la vez con el MISMO correo, cada una con su contexto y un UserManager real contra SQL Server:
/// termina una y las demas reciben EMAIL_TAKEN, sin dejar perfiles, pedidos ni nodos sin usuario. Antes las cinco
/// pasaban la comprobacion del correo, se guardaban y solo una conseguia su usuario de Identity: cuatro huerfanos.
/// Las filas se borran al final.
/// </summary>
public class SqlServerCorreoRepetidoTests
{
    private const int Altas = 5;
    private const string Marca = "sql-correo-rep";
    private static readonly HierarchyId RaizReservada = HierarchyId.Parse("/2147482900/");

    private static UserManager<ApplicationUser> Usuarios(AppDbContext db)
    {
        var opciones = new IdentityOptions();
        opciones.User.RequireUniqueEmail = true;
        return new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser, IdentityRole, AppDbContext>(db), Options.Create(opciones),
            new PasswordHasher<ApplicationUser>(), [new UserValidator<ApplicationUser>()],
            [new PasswordValidator<ApplicationUser>()], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
            null!, NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    private static SignupMemberHandler Handler(AppDbContext db)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(new DateTime(2026, 11, 29, 9, 0, 0));
        var avisos = new Mock<IPushNotificationService>();
        avisos.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
              .Returns(Task.CompletedTask);
        var cifrado = new Mock<IEncryptionService>();
        cifrado.Setup(c => c.Encrypt(It.IsAny<string>())).Returns<string>(s => "ENC:" + s);
        return new SignupMemberHandler(db, reloj.Object, Usuarios(db), avisos.Object, cifrado.Object);
    }

    [SqlServerFact]
    public async Task Cinco_altas_con_el_mismo_correo_dejan_una_sola_alta_y_ningun_huerfano()
    {
        var sufijo = Guid.NewGuid().ToString("N")[..8];
        var patrocinio = ("TC" + sufijo).ToUpperInvariant();
        var slug = $"{Marca}-{sufijo}";
        var correo = $"{slug}@prueba.test";

        await LimpiarAsync();
        await using (var db = SqlServerTestDb.Db())
        {
            db.MemberProfiles.Add(new MemberProfile
            {
                UserId = Guid.NewGuid(), MemberId = patrocinio, Email = $"sp-{slug}@prueba.test", FirstName = "S", LastName = "P",
                Country = "US", MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Active,
                EnrollDate = new DateTime(2025, 1, 1), ReplicateSiteSlug = slug, CreatedBy = Marca
            });
            db.GenealogyTree.Add(new GenealogyEntity
            {
                MemberId = patrocinio, HierarchyPath = $"/{patrocinio}/", Level = 1, Node = RaizReservada, CreatedBy = Marca
            });
            await db.SaveChangesAsync();
        }

        try
        {
            var resultados = await Task.WhenAll(Enumerable.Range(1, Altas).Select(async i =>
            {
                await using var db = SqlServerTestDb.Db();
                return await Handler(db).Handle(new SignupMemberCommand(new MemberSignupRequest
                {
                    SponsorReplicateSite = slug, FirstName = "Alta", LastName = $"Repetida{i}", Email = correo,
                    Password = "SecurePass!1", Phone = "+1-555-0200", Country = "US", State = "TX", City = "Houston",
                    Address = "1 Main St", MembershipLevelId = 2
                }), CancellationToken.None);
            }));

            resultados.Count(r => r.IsSuccess).Should().Be(1, "el correo es de una sola persona");
            resultados.Where(r => !r.IsSuccess).Select(r => r.ErrorCode).Should().OnlyContain(c => c == "EMAIL_TAKEN");

            await using var lectura = SqlServerTestDb.Db();
            (await lectura.MemberProfiles.CountAsync(m => m.Email == correo)).Should().Be(1, "sin perfiles huerfanos");
            (await lectura.GenealogyTree.CountAsync(g => g.ParentMemberId == patrocinio)).Should().Be(1, "sin nodos huerfanos");
            (await lectura.Users.CountAsync(u => u.NormalizedEmail == correo.ToUpperInvariant())).Should().Be(1);
            var miembro = await lectura.MemberProfiles.SingleAsync(m => m.Email == correo);
            (await lectura.Orders.CountAsync(o => o.MemberId == miembro.MemberId)).Should().Be(1);
        }
        finally
        {
            await LimpiarAsync();
        }
    }

    private static async Task LimpiarAsync()
    {
        await using var db = SqlServerTestDb.Db();
        var siguiente = HierarchyId.Parse("/2147482901/");
        var ids = await db.GenealogyTree.IgnoreQueryFilters()
            .Where(g => (g.Node >= RaizReservada && g.Node < siguiente) || g.CreatedBy == Marca)
            .Select(g => g.MemberId)
            .Union(db.MemberProfiles.IgnoreQueryFilters()
                .Where(m => m.Email.StartsWith(Marca) || m.Email.StartsWith("sp-" + Marca) || m.CreatedBy == Marca)
                .Select(m => m.MemberId))
            .ToListAsync();
        var usuarios = await db.Users.Where(u => u.Email!.StartsWith(Marca)).Select(u => u.Id).ToListAsync();

        await db.UserRoles.Where(r => usuarios.Contains(r.UserId)).ExecuteDeleteAsync();
        await db.Users.Where(u => usuarios.Contains(u.Id)).ExecuteDeleteAsync();
        if (ids.Count == 0) return;
        await db.RankEvaluationQueue.Where(r => ids.Contains(r.TriggerMemberId)).ExecuteDeleteAsync();
        await db.GenealogyTree.IgnoreQueryFilters().Where(g => ids.Contains(g.MemberId)).ExecuteDeleteAsync();
        await db.MembershipSubscriptions.IgnoreQueryFilters().Where(s => ids.Contains(s.MemberId)).ExecuteDeleteAsync();
        await db.Orders.IgnoreQueryFilters().Where(o => ids.Contains(o.MemberId)).ExecuteDeleteAsync();
        await db.MemberProfiles.IgnoreQueryFilters().Where(m => ids.Contains(m.MemberId)).ExecuteDeleteAsync();
    }
}
