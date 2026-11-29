using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Billing.Services.Recurring;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Domain.Exceptions;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SharedKernel.Server.Behaviors;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SelectProducts;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SignupAmbassador;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.ValidateSponsor;
using MLMConquerorGlobalEdition.SignupAPI.Middleware;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>Correcciones de la seccion 10 de docs/tecnico/signup.md (puntos 3, 4, 6, 10, 11, 12 y 13).</summary>
public class CorreccionesDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 29, 9, 0, 0);

    // ── 3. Una excepcion de dominio llega al cliente con su codigo (422), no como INTERNAL_ERROR ──────

    private static ErrorHandlingBehavior<SignupAmbassadorCommand, Result<SignupResponse>> Comportamiento(Mock<IErrorTrackingService> errores)
    {
        var env = new Mock<IHostEnvironment>();
        env.Setup(e => e.EnvironmentName).Returns("Production");
        env.Setup(e => e.ApplicationName).Returns("SignupAPI");
        return new(errores.Object, new HttpContextAccessor(), env.Object,
            NullLogger<ErrorHandlingBehavior<SignupAmbassadorCommand, Result<SignupResponse>>>.Instance);
    }

    [Fact]
    public async Task El_comportamiento_deja_pasar_las_excepciones_de_dominio_al_middleware()
    {
        var errores = new Mock<IErrorTrackingService>();

        var accion = () => Comportamiento(errores).Handle(new SignupAmbassadorCommand(new AmbassadorSignupRequest()),
            () => throw new DuplicateReplicateSiteException("ocupado"), default);

        await accion.Should().ThrowAsync<DuplicateReplicateSiteException>();
        errores.Verify(e => e.TrackAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "INTERNAL_ERROR",
            It.IsAny<Exception>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never, "no es un error interno");
    }

    [Fact]
    public async Task El_comportamiento_sigue_convirtiendo_lo_inesperado_en_INTERNAL_ERROR()
    {
        var r = await Comportamiento(new Mock<IErrorTrackingService>()).Handle(
            new SignupAmbassadorCommand(new AmbassadorSignupRequest()), () => throw new InvalidOperationException("x"), default);

        r.ErrorCode.Should().Be("INTERNAL_ERROR");
    }

    [Fact]
    public void La_marca_de_excepcion_de_dominio_coincide_con_el_tipo_del_dominio()
    {
        DomainExceptionMarker.TypeName.Should().Be(typeof(DomainException).FullName);
        DomainExceptionMarker.Is(new DuplicateReplicateSiteException("x")).Should().BeTrue();
        DomainExceptionMarker.Is(new InvalidOperationException()).Should().BeFalse();
    }

    [Fact]
    public async Task El_middleware_responde_422_con_DUPLICATE_REPLICATE_SITE()
    {
        var env = new Mock<IHostEnvironment>();
        env.Setup(e => e.ApplicationName).Returns("SignupAPI");
        var middleware = new DomainExceptionMiddleware(_ => throw new DuplicateReplicateSiteException("ocupado"),
            NullLogger<DomainExceptionMiddleware>.Instance, env.Object);
        var contexto = new DefaultHttpContext();
        contexto.Response.Body = new MemoryStream();
        var errores = new Mock<IErrorTrackingService>();
        errores.Setup(e => e.GetUserMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync("taken");

        await middleware.InvokeAsync(contexto, errores.Object);

        contexto.Response.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        contexto.Response.Body.Position = 0;
        (await new StreamReader(contexto.Response.Body).ReadToEndAsync()).Should().Contain("DUPLICATE_REPLICATE_SITE");
    }

    // ── 4. validate-sponsor exige patrocinador activo, como la fase 1 ───────────────────────────────

    [Theory]
    [InlineData(MemberAccountStatus.Pending)]
    [InlineData(MemberAccountStatus.Inactive)]
    [InlineData(MemberAccountStatus.Suspended)]
    [InlineData(MemberAccountStatus.Terminated)]
    public async Task Validate_sponsor_rechaza_un_patrocinador_que_no_esta_activo(MemberAccountStatus estado)
    {
        await using var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "AMB-200001", FirstName = "P", LastName = "Q", ReplicateSiteSlug = "pq-site", Status = estado,
            MemberType = MemberType.Ambassador, Country = "US", EnrollDate = Ahora, CreatedBy = "seed"
        });
        await db.SaveChangesAsync();

        var porSlug = await new ValidateSponsorHandler(db).Handle(new ValidateSponsorQuery("pq-site"), default);
        var porId   = await new ValidateSponsorHandler(db).Handle(new ValidateSponsorQuery("AMB-200001"), default);

        porSlug.ErrorCode.Should().Be("SPONSOR_NOT_FOUND");
        porId.ErrorCode.Should().Be("SPONSOR_NOT_FOUND");
    }

    // ── 6. El nivel de la suscripcion sale de los productos elegidos ────────────────────────────────

    [Fact]
    public async Task Select_products_alinea_el_nivel_de_la_suscripcion_con_el_de_los_productos()
    {
        await using var db = InMemoryDbHelper.Create();
        foreach (var (id, nombre) in new[] { (2, "VIP"), (3, "Elite") })
            db.MembershipLevels.Add(new MembershipLevel
            {
                Id = id, Name = nombre, Description = "d", Price = 1, RenewalPrice = 1, IsActive = true, IsFree = false,
                IsAutoRenew = true, CreatedBy = "seed", CreationDate = Ahora
            });
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Elite", Description = "d", ImageUrl = "i", SetupFee = 239.97m, MonthlyFee = 119.97m,
            MembershipLevelId = 3, IsActive = true, CreatedBy = "seed", CreationDate = Ahora
        });
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "AMB-1", Email = "a@b.c", FirstName = "A", LastName = "B", Country = "US",
            MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Pending, EnrollDate = Ahora, CreatedBy = "t"
        });
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            Id = "SUB-1", MemberId = "AMB-1", MembershipLevelId = 2, SubscriptionStatus = MembershipStatus.Pending,
            LastOrderId = "ORD-1", CreatedBy = "t"
        });
        db.Orders.Add(new Orders
        {
            Id = "ORD-1", MemberId = "AMB-1", Status = OrderStatus.Pending, OrderDate = Ahora, MembershipSubscriptionId = "SUB-1",
            CreatedBy = "t"
        });
        await db.SaveChangesAsync();
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(c => c.Now).Returns(Ahora);

        var r = await new SelectProductsHandler(db, reloj.Object)
            .Handle(new SelectProductsCommand("ORD-1", new SelectProductsRequest { ProductIds = ["ELITE"] }), default);

        r.IsSuccess.Should().BeTrue();
        (await db.MembershipSubscriptions.AsNoTracking().SingleAsync()).MembershipLevelId
            .Should().Be(3, "el cuerpo de la fase 1 decia VIP, pero lo que se compra es Elite");
    }

    // ── 10. La activacion encola la evaluacion de rango de la linea ─────────────────────────────────

    [Fact]
    public async Task La_activacion_encola_la_evaluacion_de_rango_de_la_linea_de_patrocinio()
    {
        await using var db = InMemoryDbHelper.Create();
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = "AMB-P", ParentMemberId = "AMB-A", HierarchyPath = "/AMB-A/AMB-P/", Node = HierarchyId.Parse("/1/1/"),
            Level = 2, CreatedBy = "seed"
        });
        var nuevo = new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "AMB-NUEVO", SponsorMemberId = "AMB-P", FirstName = "N", LastName = "A",
            Email = "n@a.test", Country = "US", MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Pending, CreatedBy = "seed"
        };
        var pedido = new Orders { MemberId = "AMB-NUEVO", Status = OrderStatus.Pending, CreatedBy = "seed" };
        var suscripcion = new MembershipSubscription
        {
            MemberId = "AMB-NUEVO", MembershipLevelId = 2, SubscriptionStatus = MembershipStatus.Pending, CreatedBy = "seed"
        };
        db.AddRange(nuevo, pedido, suscripcion);
        await db.SaveChangesAsync();

        await new SignupActivationService(db, Mock.Of<ISponsorBonusService>(), Mock.Of<IFastStartBonusService>(),
                Mock.Of<IRecurringBillingEnrollmentService>())
            .ActivateAsync(pedido, nuevo, suscripcion, 0, Ahora, "n@a.test", default);
        await db.SaveChangesAsync();

        var cola = await db.RankEvaluationQueue.AsNoTracking().ToListAsync();
        cola.Select(q => q.EvaluateMemberId).Should().BeEquivalentTo(["AMB-P", "AMB-A"]);
        cola.Should().OnlyContain(q => q.TriggerMemberId == "AMB-NUEVO"
                                    && q.TriggerEvent == RankEvaluationTrigger.Enrollment && q.TriggerDate == Ahora);
    }

    // ── 11. Indice en CommissionCountDowns.MemberId ──────────────────────────────────────────────────

    [Fact]
    public void CommissionCountDowns_tiene_indice_por_MemberId()
    {
        using var db = InMemoryDbHelper.Create();
        var tipo = db.Model.FindEntityType(typeof(MemberCommissionCountDown))!;

        tipo.GetIndexes().Should().Contain(i => i.Properties.Count == 1 && i.Properties[0].Name == nameof(MemberCommissionCountDown.MemberId),
            "FastStartBonusService busca el contador por MemberId en cada activacion de un Elite o Turbo");
    }

    // ── 12. Pendientes de colocar: solo ambassadors activos ──────────────────────────────────────────

    private static void Miembro(AppDbContext db, string id, MemberType tipo, MemberAccountStatus estado) =>
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = id, SponsorMemberId = "AMB-SPONSOR", FirstName = "F", LastName = "L",
            Email = id + "@x.test", Country = "US", MemberType = tipo, Status = estado, EnrollDate = Ahora.AddDays(-40), CreatedBy = "seed"
        });

    [Fact]
    public async Task Los_pendientes_de_colocar_excluyen_clientes_y_altas_no_activas()
    {
        await using var db = InMemoryDbHelper.Create();
        Miembro(db, "AMB-ACTIVO", MemberType.Ambassador, MemberAccountStatus.Active);
        Miembro(db, "AMB-PENDIENTE", MemberType.Ambassador, MemberAccountStatus.Pending);
        Miembro(db, "MBR-CLIENTE", MemberType.ExternalMember, MemberAccountStatus.Active);
        await db.SaveChangesAsync();

        var pendientes = await PendingPlacements.Query(db, Ahora.AddDays(-ReglasDelAlta.PlazoDeColocacionDias)).ToListAsync();

        pendientes.Select(p => p.MemberId).Should().Equal("AMB-ACTIVO");
    }

    [Fact]
    public async Task PlaceBulkAsync_no_coloca_clientes_ni_altas_no_activas()
    {
        await using var db = InMemoryDbHelper.Create();
        Miembro(db, "AMB-PENDIENTE", MemberType.Ambassador, MemberAccountStatus.Pending);
        Miembro(db, "MBR-CLIENTE", MemberType.ExternalMember, MemberAccountStatus.Active);
        await db.SaveChangesAsync();
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(c => c.Now).Returns(Ahora);

        var r = await new PlacementService(db, reloj.Object)
            .PlaceBulkAsync([("AMB-PENDIENTE", "AMB-SPONSOR"), ("MBR-CLIENTE", "AMB-SPONSOR")]);

        r.IsSuccess.Should().BeTrue();
        r.Value!.Placed.Should().Be(0);
        r.Value.Skipped.Should().Be(2, "no se colocan: no son ambassadors activos");
        (await db.DualTeamTree.CountAsync()).Should().Be(0);
    }

    // ── 13. Reglas en un solo sitio ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Las_reglas_del_alta_tienen_los_valores_vigentes()
    {
        ReglasDelAlta.PlazoDeColocacionDias.Should().Be(30);
        ReglasDelAlta.VentanaDeReversionDias.Should().Be(14);
        ReglasDelAlta.NivelesConFastStart.Should().Equal(3, 4);
        var v = ReglasDelAlta.VentanasIniciales(Ahora);
        (v.W1Inicio, v.W1Fin, v.W1ExtendidaFin, v.W2Inicio, v.W2Fin, v.W3Inicio, v.W3Fin).Should().Be(
            (Ahora, Ahora.AddDays(7), Ahora.AddDays(14), Ahora.AddDays(7), Ahora.AddDays(14), Ahora.AddDays(14), Ahora.AddDays(21)));
    }

    private static string Fuente(string relativo)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, relativo));
    }

    [Theory]
    [InlineData("MLMConquerorGlobalEdition.SignupAPI/Features/Placement/Commands/PlaceMember/PlaceMemberHandler.cs", "ReglasDelAlta.PlazoDeColocacionDias")]
    [InlineData("MLMConquerorGlobalEdition.BizCenter/Jobs/AutoPlacementJob.cs", "ReglasDelAlta.PlazoDeColocacionDias")]
    [InlineData("MLMConquerorGlobalEdition.SignupAPI/Features/Signups/Commands/SignupAmbassador/SignupAmbassadorHandler.cs", "ReglasDelAlta.VentanasIniciales")]
    public void El_flujo_del_alta_lee_las_reglas_de_la_fuente_unica(string archivo, string regla)
        => Fuente(archivo).Should().Contain(regla);
}
