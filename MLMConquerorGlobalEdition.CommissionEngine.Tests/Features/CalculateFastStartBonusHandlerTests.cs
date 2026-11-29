using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateFastStartBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// El endpoint viejo POST calculate/fast-start-bonus usa la regla vigente (la del alta y el barrido): hacen
/// falta dos reclutas Elite/Turbo activos en una ventana abierta del patrocinador, se paga la mitad y la otra
/// mitad queda retenida hasta la recompra, y cada ventana se gana una sola vez.
/// </summary>
public class CalculateFastStartBonusHandlerTests
{
    private static readonly DateTime Ahora = new(2026, 3, 20, 12, 0, 0);

    private static CalculateFastStartBonusHandler Handler(AppDbContext db)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(d => d.Now).Returns(Ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("admin");
        return new CalculateFastStartBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static async Task<AppDbContext> EscenarioAsync(params string[] reclutas)
    {
        var db = InMemoryDbHelper.Create();
        var userId = Guid.NewGuid();
        var sponsor = Miembro("SPON", null, Ahora.AddDays(-3), userId);
        db.MemberProfiles.Add(sponsor);
        db.CommissionCountDowns.Add(new MemberCommissionCountDown
        {
            MemberId = userId, Member = sponsor,
            FastStartBonus1Start = Ahora.AddDays(-3), FastStartBonus1End = Ahora.AddDays(4),
            FastStartBonus1ExtendedStart = Ahora.AddDays(-3), FastStartBonus1ExtendedEnd = Ahora.AddDays(11),
            FastStartBonus2Start = Ahora.AddDays(4), FastStartBonus2End = Ahora.AddDays(11),
            FastStartBonus3Start = Ahora.AddDays(11), FastStartBonus3End = Ahora.AddDays(18),
            CreatedBy = "t",
        });
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 4, Name = "FSB W1", CommissionCategoryId = 2, IsActive = true, IsPaidOnSignup = true,
            TriggerOrder = 1, LevelNo = 1, Amount = 150m, PaymentDelayDays = 4, CreatedBy = "t",
        });
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Elite", Description = "", ImageUrl = "", MonthlyFee = 99, SetupFee = 0,
            MembershipLevelId = 3, IsActive = true, CreatedBy = "t",
        });
        var dia = 2;
        foreach (var id in reclutas)
        {
            var alta = Ahora.AddDays(-dia--);
            db.MemberProfiles.Add(Miembro(id, "SPON", alta, Guid.NewGuid()));
            db.MembershipSubscriptions.Add(new MembershipSubscription
            {
                MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
                ChangeReason = SubscriptionChangeReason.New, StartDate = alta, CreatedBy = "t",
            });
            db.Orders.Add(new Orders
            {
                Id = $"O-{id}", MemberId = id, Status = OrderStatus.Completed, TotalAmount = 99, OrderDate = alta, CreatedBy = "t",
            });
            db.OrderDetails.Add(new OrderDetail { OrderId = $"O-{id}", ProductId = "ELITE", Quantity = 1, UnitPrice = 99, CreatedBy = "t" });
        }
        await db.SaveChangesAsync();
        return db;
    }

    private static MemberProfile Miembro(string id, string? sponsor, DateTime alta, Guid userId) => new()
    {
        MemberId = id, UserId = userId, FirstName = id, LastName = "X", MemberType = MemberType.Ambassador,
        EnrollDate = alta, Country = "US", SponsorMemberId = sponsor, CreatedBy = "t",
    };

    [Fact]
    public async Task Pedido_inexistente_falla()
    {
        await using var db = await EscenarioAsync();

        var r = await Handler(db).Handle(new CalculateFastStartBonusCommand("ORD-GHOST", "R1"), CancellationToken.None);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("ORDER_NOT_FOUND");
    }

    [Fact]
    public async Task Con_un_solo_recluta_no_paga()
    {
        await using var db = await EscenarioAsync("R1");

        var r = await Handler(db).Handle(new CalculateFastStartBonusCommand("O-R1", "R1"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.RecordsCreated.Should().Be(0);
        db.CommissionEarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Con_dos_reclutas_paga_la_mitad_y_retiene_la_otra_hasta_la_recompra()
    {
        await using var db = await EscenarioAsync("R1", "R2");

        var r = await Handler(db).Handle(new CalculateFastStartBonusCommand("O-R2", "R2"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var pagada = db.CommissionEarnings.Single(e => e.Status == CommissionEarningStatus.Pending);
        pagada.BeneficiaryMemberId.Should().Be("SPON");
        pagada.Amount.Should().Be(75m);
        pagada.SourceOrderId.Should().Be("O-R2");
        var retenidas = db.CommissionEarnings.Where(e => e.Status == CommissionEarningStatus.OnHold).ToList();
        retenidas.Should().HaveCount(2);
        retenidas.Sum(e => e.Amount).Should().Be(75m);
        retenidas.Select(e => e.SourceMemberId).Should().BeEquivalentTo(new[] { "R1", "R2" });
    }

    [Fact]
    public async Task Llamado_dos_veces_no_vuelve_a_pagar_la_ventana()
    {
        await using var db = await EscenarioAsync("R1", "R2");

        await Handler(db).Handle(new CalculateFastStartBonusCommand("O-R2", "R2"), CancellationToken.None);
        var otra = await Handler(db).Handle(new CalculateFastStartBonusCommand("O-R2", "R2"), CancellationToken.None);

        otra.Value!.RecordsCreated.Should().Be(0);
        db.CommissionEarnings.Count(e => e.Status == CommissionEarningStatus.Pending).Should().Be(1);
    }
}
