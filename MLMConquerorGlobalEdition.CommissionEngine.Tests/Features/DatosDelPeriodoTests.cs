using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateCarBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Un mes del Car o una semana del Boost que ya paso se califica con los datos de entonces, no con los de hoy:
/// las suscripciones activas al cierre del mes y el rango de por vida alcanzado antes del cierre de la semana.
/// </summary>
public class DatosDelPeriodoTests
{
    private static readonly DateTime Ahora   = new(2026, 3, 25, 12, 0, 0); // miercoles
    private static readonly DateTime Febrero = new(2026, 2, 1);

    private static (Mock<IDateTimeProvider>, Mock<ICurrentUserService>) Contexto(DateTime? ahora = null)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(ahora ?? Ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("system");
        return (reloj, usuario);
    }

    private static CalculateCarBonusHandler Car(Repository.Context.AppDbContext db, DateTime? ahora = null)
    {
        var (reloj, usuario) = Contexto(ahora);
        return new CalculateCarBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static MembershipSubscription Elite(Repository.Context.AppDbContext db, string id, DateTime desde)
    {
        var s = new MembershipSubscription
        {
            MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            StartDate = desde, CreatedBy = "seed", CreationDate = desde
        };
        db.MembershipSubscriptions.Add(s);
        return s;
    }

    private static void Nodo(Repository.Context.AppDbContext db, string id, string node) =>
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = id, HierarchyPath = "/" + id + "/", Level = 1, Node = HierarchyId.Parse(node), CreatedBy = "seed"
        });

    /// <summary>Cambia el estado como lo hace el sistema: la suscripcion y su fila de historial en el mismo guardado.</summary>
    private static async Task CambiarEstadoAsync(Repository.Context.AppDbContext db, MembershipSubscription s,
        MembershipStatus nuevo, DateTime cuando)
    {
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = s.MemberId, SubscriptionId = s.Id, MembershipLevelId = s.MembershipLevelId,
            OldStatus = s.SubscriptionStatus, NewStatus = nuevo, ChangedAt = cuando, CreatedBy = "seed"
        });
        s.SubscriptionStatus = nuevo;
        await db.SaveChangesAsync();
    }

    private static CommissionType TipoCar(int equipo) => new()
    {
        Id = 85, CommissionCategoryId = 4, Name = "Car Bonus", IsActive = true,
        PersonalPoints = 6, TeamPoints = equipo, Amount = 500m, CreatedBy = "seed", CreationDate = Ahora
    };

    [Fact]
    public async Task Car_un_mes_pasado_cuenta_a_quien_estaba_activo_entonces_aunque_hoy_este_cancelado()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoCar(equipo: 12));
        Elite(db, "A", new DateTime(2026, 1, 1));
        Elite(db, "B", new DateTime(2026, 1, 1));
        var c = Elite(db, "C", new DateTime(2026, 1, 1));
        Nodo(db, "A", "/1/");
        Nodo(db, "B", "/1/1/");
        Nodo(db, "C", "/1/2/");
        await db.SaveChangesAsync();
        await CambiarEstadoAsync(db, c, MembershipStatus.Cancelled, new DateTime(2026, 3, 5)); // en marzo

        var r = await Car(db).Handle(new CalculateCarBonusCommand(Febrero), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        (await db.CommissionEarnings.Select(e => e.BeneficiaryMemberId).ToListAsync())
            .Should().Equal(new[] { "A" }, "en febrero B y C estaban activos (12 puntos); C se cancelo en marzo");
    }

    [Fact]
    public async Task Car_un_mes_pasado_no_cuenta_a_quien_empezo_despues_ni_a_quien_estaba_cancelado_entonces()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoCar(equipo: 12));
        Elite(db, "A", new DateTime(2026, 1, 1));
        Elite(db, "B", new DateTime(2026, 1, 1));
        Elite(db, "D", new DateTime(2026, 3, 10));          // empezo en marzo
        var e = Elite(db, "E", new DateTime(2026, 1, 1));   // cancelado en enero y reactivado en marzo
        Nodo(db, "A", "/1/");
        Nodo(db, "B", "/1/1/");
        Nodo(db, "D", "/1/2/");
        Nodo(db, "E", "/1/3/");
        await db.SaveChangesAsync();
        await CambiarEstadoAsync(db, e, MembershipStatus.Cancelled, new DateTime(2026, 1, 20));
        await CambiarEstadoAsync(db, e, MembershipStatus.Active, new DateTime(2026, 3, 3));

        var febrero = await Car(db).Handle(new CalculateCarBonusCommand(Febrero), CancellationToken.None);
        // Marzo se calcula cuando cierra (el job del 1 de abril): el mes en curso no se calcula.
        var marzo   = await Car(db, new DateTime(2026, 4, 1, 1, 30, 0))
            .Handle(new CalculateCarBonusCommand(new DateTime(2026, 3, 1)), CancellationToken.None);

        febrero.Value!.RecordsCreated.Should().Be(0, "en febrero solo B estaba activo bajo A (6 de 12)");
        febrero.Value.SkippedReasons.Should().Contain(s => s.StartsWith("A: team points 6"));
        marzo.Value!.RecordsCreated.Should().Be(1, "en marzo B, D y E estan activos (18)");
    }

    [Fact]
    public async Task La_fila_del_alta_en_el_historial_no_esconde_una_suscripcion_importada()
    {
        // Una suscripcion importada hoy con StartDate de hace meses: su fila de alta (OldStatus null) lleva la hora
        // de la importacion, pero existia desde su StartDate.
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(TipoCar(equipo: 6));
        Elite(db, "A", new DateTime(2025, 6, 1));
        var b = Elite(db, "B", new DateTime(2025, 6, 1));
        Nodo(db, "A", "/1/");
        Nodo(db, "B", "/1/1/");
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = "B", SubscriptionId = b.Id, MembershipLevelId = 3, OldStatus = null,
            NewStatus = MembershipStatus.Active, ChangedAt = Ahora, CreatedBy = "importacion"
        });
        await db.SaveChangesAsync();

        var r = await Car(db).Handle(new CalculateCarBonusCommand(Febrero), CancellationToken.None);

        r.Value!.RecordsCreated.Should().Be(1);
    }

    [Fact]
    public async Task El_barrido_del_Car_solo_recupera_el_mes_anterior()
    {
        var meses = new List<DateTime?>();
        var mediator = new Mock<IMediator>();
        mediator.Setup(m => m.Send(It.IsAny<CalculateCarBonusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>(
                (req, _) => meses.Add(((CalculateCarBonusCommand)req).PeriodDate))
            .ReturnsAsync(Result<CalculationResultResponse>.Success(new CalculationResultResponse()));
        var (reloj, _) = Contexto();

        await new CarBonusSweepJob(mediator.Object, reloj.Object, Mock.Of<ILogger<CarBonusSweepJob>>())
            .ExecuteAsync(CancellationToken.None);

        meses.Should().Equal(Febrero);
    }

    [Fact]
    public async Task Boost_un_rango_alcanzado_despues_de_la_semana_no_la_califica()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 50, CommissionCategoryId = 5, Name = "Boost Gold", IsActive = true, TriggerOrder = 1,
            NewMembers = 1, Amount = 600m, LifeTimeRank = 3, MaxEnrollmentTeamPointsPerBranch = 0,
            CreatedBy = "seed", CreationDate = Ahora
        });
        db.RankDefinitions.Add(new RankDefinition { Id = 3, Name = "Gold", SortOrder = 3, CreatedBy = "seed" });
        var lunes = new DateTime(2026, 3, 9);
        // U llego a Gold el 20 de marzo, despues de la semana del 9 al 15.
        db.MemberRankHistories.Add(new MemberRankHistory
        {
            MemberId = "U", RankDefinitionId = 3, AchievedAt = new DateTime(2026, 3, 20), CreatedBy = "seed"
        });
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Elite", Description = "", ImageUrl = "", MonthlyFee = 99, SetupFee = 0, IsActive = true,
            MembershipLevelId = 3, CreatedBy = "seed"
        });
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "N", FirstName = "N", LastName = "N", MemberType = MemberType.Ambassador,
            Status = MemberAccountStatus.Active, EnrollDate = lunes.AddDays(2), Country = "US", CreatedBy = "seed"
        });
        db.Orders.Add(new Orders
        {
            Id = "O-N", MemberId = "N", Status = OrderStatus.Completed, TotalAmount = 99, OrderDate = lunes.AddDays(2),
            CreatedBy = "seed"
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = "O-N", ProductId = "ELITE", Quantity = 1, UnitPrice = 99, CreatedBy = "seed" });
        db.GenealogyTree.Add(new GenealogyEntity { MemberId = "N", HierarchyPath = "/U/N/", Level = 2, CreatedBy = "seed" });
        await db.SaveChangesAsync();
        var (reloj, usuario) = Contexto();

        var r = await new CalculateBoostBonusHandler(db, reloj.Object, usuario.Object)
            .Handle(new CalculateBoostBonusCommand(lunes), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.RecordsCreated.Should().Be(0, "en esa semana U todavia no era Gold");
    }
}
