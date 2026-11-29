using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Identity;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupAmbassador;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupMember;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// Fase 1 del alta:
/// <list type="bullet">
/// <item>Sin huerfanos: si Identity no crea el usuario no queda perfil, pedido, suscripcion, nodo ni contador, y el
/// aviso a la linea solo sale cuando todo se confirmo. Un correo repetido que Identity rechaza es EMAIL_TAKEN.</item>
/// <item>Sin patrocinador (sin slug) el alta cuelga del miembro corporativo configurado (decision de Nick), nunca
/// una raiz nueva.</item>
/// <item>La cola de rango no se llena en la fase 1 (antes del pago): la llena la activacion.</item>
/// </list>
/// </summary>
public class AltaAtomicaYCorporativaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 29, 9, 0, 0);

    private sealed record Montaje(Mock<UserManager<ApplicationUser>> Usuarios, Mock<IPushNotificationService> Avisos, List<string> Orden);

    private static Montaje Dobles(IdentityResult? creacion = null)
    {
        var orden = new List<string>();
        var usuarios = UserManagerHelper.Create();
        usuarios.Setup(u => u.FindByEmailAsync(It.IsAny<string>())).ReturnsAsync((ApplicationUser?)null);
        usuarios.Setup(u => u.CreateAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
                .Callback(() => orden.Add("identity"))
                .ReturnsAsync(creacion ?? IdentityResult.Success);
        usuarios.Setup(u => u.AddToRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
                .ReturnsAsync(IdentityResult.Success);
        var avisos = new Mock<IPushNotificationService>();
        avisos.Setup(p => p.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
              .Callback(() => orden.Add("push"))
              .Returns(Task.CompletedTask);
        return new Montaje(usuarios, avisos, orden);
    }

    private static IDateTimeProvider Reloj()
    {
        var r = new Mock<IDateTimeProvider>();
        r.Setup(x => x.Now).Returns(Ahora);
        return r.Object;
    }

    private static IEncryptionService Cifrado()
    {
        var c = new Mock<IEncryptionService>();
        c.Setup(x => x.Encrypt(It.IsAny<string>())).Returns<string>(s => "ENC:" + s);
        return c.Object;
    }

    private static void Nivel(AppDbContext db)
    {
        db.MembershipLevels.Add(new MembershipLevel
        {
            Id = 2, Name = "VIP", Description = "d", Price = 40, RenewalPrice = 40, IsActive = true, IsAutoRenew = true,
            SortOrder = 2, CreatedBy = "seed", CreationDate = Ahora
        });
        db.SaveChanges();
    }

    private static void Patrocinador(AppDbContext db, string memberId = "AMB-100001", string slug = "sponsor-site",
        MemberAccountStatus estado = MemberAccountStatus.Active)
    {
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = memberId, FirstName = "S", LastName = "P", Email = "s@p.test", Country = "US",
            MemberType = MemberType.Ambassador, Status = estado, ReplicateSiteSlug = slug, EnrollDate = Ahora.AddYears(-1),
            CreatedBy = "seed"
        });
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = memberId, HierarchyPath = $"/{memberId}/", Node = HierarchyId.Parse("/1/"), Level = 1, CreatedBy = "seed"
        });
        db.SaveChanges();
    }

    private static AmbassadorSignupRequest Embajador(string? patrocinio = "sponsor-site", string correo = "nuevo@prueba.test") => new()
    {
        SponsorReplicateSite = patrocinio, FirstName = "Ana", LastName = "Paz", DateOfBirth = new DateTime(1990, 1, 1),
        Email = correo, Password = "SecurePass!1", ConfirmPassword = "SecurePass!1", Phone = "+1-555-0100", Country = "US",
        State = "FL", City = "Miami", Address = "1 Ocean", ZipCode = "33139", MembershipLevelId = 2
    };

    private static MemberSignupRequest Cliente(string? patrocinio = "sponsor-site", string correo = "cliente@prueba.test") => new()
    {
        SponsorReplicateSite = patrocinio, FirstName = "Leo", LastName = "Paz", Email = correo, Password = "SecurePass!1",
        Phone = "+1-555-0100", Country = "US", State = "FL", City = "Miami", Address = "1 Ocean", MembershipLevelId = 2
    };

    private static SignupAmbassadorHandler HandlerEmbajador(AppDbContext db, Montaje m)
        => new(db, Reloj(), m.Usuarios.Object, m.Avisos.Object, Cifrado());

    private static SignupMemberHandler HandlerCliente(AppDbContext db, Montaje m)
        => new(db, Reloj(), m.Usuarios.Object, m.Avisos.Object, Cifrado());

    private static async Task SinRastroDelAltaAsync(AppDbContext db, string correo)
    {
        db.ChangeTracker.Clear();
        var ids = await db.MemberProfiles.Where(x => x.Email == correo).Select(x => x.MemberId).ToListAsync();
        ids.Should().BeEmpty("sin usuario de Identity no queda perfil");
        (await db.Orders.CountAsync()).Should().Be(0, "ni pedido");
        (await db.MembershipSubscriptions.CountAsync()).Should().Be(0, "ni suscripcion");
        (await db.GenealogyTree.CountAsync(g => g.ParentMemberId != null)).Should().Be(0, "ni nodo en el arbol de inscripcion");
        (await db.CommissionCountDowns.CountAsync()).Should().Be(0, "ni contador del FSB");
        (await db.Wallets.CountAsync()).Should().Be(0, "ni billetera");
        (await db.RankEvaluationQueue.CountAsync()).Should().Be(0);
    }

    // ── 2. Sin huerfanos ────────────────────────────────────────────────────

    [Fact]
    public async Task Ambassador_si_Identity_falla_no_queda_nada_y_no_se_avisa_a_la_linea()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        Patrocinador(db);
        var m = Dobles(IdentityResult.Failed(new IdentityError { Code = "PasswordTooShort", Description = "corta" }));

        var r = await HandlerEmbajador(db, m).Handle(new SignupAmbassadorCommand(Embajador()), default);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("IDENTITY_CREATE_FAILED");
        await SinRastroDelAltaAsync(db, "nuevo@prueba.test");
        m.Orden.Should().NotContain("push", "el aviso sale solo cuando el alta se confirmo");
    }

    [Fact]
    public async Task Cliente_si_Identity_falla_no_queda_nada_y_no_se_avisa_a_la_linea()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        Patrocinador(db);
        var m = Dobles(IdentityResult.Failed(new IdentityError { Code = "InvalidUserName", Description = "x" }));

        var r = await HandlerCliente(db, m).Handle(new SignupMemberCommand(Cliente()), default);

        r.IsSuccess.Should().BeFalse();
        await SinRastroDelAltaAsync(db, "cliente@prueba.test");
        m.Orden.Should().NotContain("push");
    }

    [Theory]
    [InlineData("DuplicateEmail")]
    [InlineData("DuplicateUserName")]
    public async Task Un_correo_que_Identity_rechaza_por_repetido_es_EMAIL_TAKEN(string codigo)
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        Patrocinador(db);
        var m = Dobles(IdentityResult.Failed(new IdentityError { Code = codigo, Description = "taken" }));

        var r = await HandlerEmbajador(db, m).Handle(new SignupAmbassadorCommand(Embajador()), default);

        r.ErrorCode.Should().Be("EMAIL_TAKEN");
        await SinRastroDelAltaAsync(db, "nuevo@prueba.test");
    }

    [Fact]
    public async Task El_aviso_a_la_linea_sale_despues_de_crear_el_usuario()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        Patrocinador(db);
        var m = Dobles();

        var r = await HandlerEmbajador(db, m).Handle(new SignupAmbassadorCommand(Embajador()), default);

        r.IsSuccess.Should().BeTrue();
        m.Orden.Should().StartWith("identity").And.Contain("push");
    }

    // ── 5. Sin patrocinador: el miembro corporativo ─────────────────────────

    [Fact]
    public async Task Ambassador_sin_patrocinador_cuelga_del_miembro_corporativo()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        RaizCorporativaDePrueba.Sembrar(db);

        var r = await HandlerEmbajador(db, Dobles()).Handle(new SignupAmbassadorCommand(Embajador(patrocinio: null)), default);

        r.IsSuccess.Should().BeTrue();
        db.ChangeTracker.Clear();
        var perfil = await db.MemberProfiles.SingleAsync(x => x.MemberId == r.Value!.MemberId);
        perfil.SponsorMemberId.Should().Be(SignupSponsor.DefaultCorporateMemberId);
        var nodo = await db.GenealogyTree.SingleAsync(g => g.MemberId == r.Value!.MemberId);
        nodo.ParentMemberId.Should().Be(SignupSponsor.DefaultCorporateMemberId);
        nodo.HierarchyPath.Should().StartWith($"/{SignupSponsor.DefaultCorporateMemberId}/");
        (await db.DualTeamTree.CountAsync()).Should().Be(0, "ya no nace una raiz del binario: se coloca como cualquier alta");
    }

    [Fact]
    public async Task Cliente_sin_patrocinador_cuelga_del_miembro_corporativo()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        RaizCorporativaDePrueba.Sembrar(db);

        var r = await HandlerCliente(db, Dobles()).Handle(new SignupMemberCommand(Cliente(patrocinio: "  ")), default);

        r.IsSuccess.Should().BeTrue();
        (await db.MemberProfiles.AsNoTracking().SingleAsync(x => x.MemberId == r.Value!.MemberId))
            .SponsorMemberId.Should().Be(SignupSponsor.DefaultCorporateMemberId);
    }

    [Fact]
    public async Task El_miembro_corporativo_se_puede_configurar_en_GlobalParameters()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        RaizCorporativaDePrueba.Sembrar(db, "CORP-777");
        db.GlobalParameters.Add(new GlobalParameter
        {
            Key = SignupSponsor.CorporateMemberParameterKey, Value = "CORP-777", CreatedBy = "seed", CreationDate = Ahora
        });
        db.SaveChanges();

        var r = await HandlerEmbajador(db, Dobles()).Handle(new SignupAmbassadorCommand(Embajador(patrocinio: null)), default);

        r.IsSuccess.Should().BeTrue();
        (await db.MemberProfiles.AsNoTracking().SingleAsync(x => x.MemberId == r.Value!.MemberId))
            .SponsorMemberId.Should().Be("CORP-777");
    }

    [Fact]
    public async Task Sin_miembro_corporativo_activo_el_alta_sin_patrocinador_falla_cerrada()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        RaizCorporativaDePrueba.Sembrar(db, estado: MemberAccountStatus.Inactive);

        var r = await HandlerEmbajador(db, Dobles()).Handle(new SignupAmbassadorCommand(Embajador(patrocinio: null)), default);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be(SignupSponsor.CorporateSponsorNotConfiguredCode);
        (await db.Orders.CountAsync()).Should().Be(0);
    }

    // ── 10. La cola de rango no se llena antes del pago ──────────────────────

    [Fact]
    public async Task La_fase_1_no_encola_evaluaciones_de_rango()
    {
        await using var db = InMemoryDbHelper.Create();
        Nivel(db);
        Patrocinador(db);

        (await HandlerEmbajador(db, Dobles()).Handle(new SignupAmbassadorCommand(Embajador()), default)).IsSuccess.Should().BeTrue();
        (await HandlerCliente(db, Dobles()).Handle(new SignupMemberCommand(Cliente()), default)).IsSuccess.Should().BeTrue();

        (await db.RankEvaluationQueue.CountAsync()).Should().Be(0, "la cola la llena la activacion, con el alta ya pagada");
    }
}
