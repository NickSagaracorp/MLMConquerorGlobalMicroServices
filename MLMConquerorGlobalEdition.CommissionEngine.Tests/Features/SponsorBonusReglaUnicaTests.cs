using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateSponsorBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Events;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// La ruta manual del Sponsor Bonus (POST calculate/sponsor-bonus) usa la misma regla que el alta y el barrido:
/// el Member Bonus es el tipo de categoria 1 del nivel (nunca un Builder del mismo nivel), las promociones se
/// anclan en la fecha del pedido de alta y solo paga sobre el pedido de alta, no sobre una renovacion.
/// </summary>
public class SponsorBonusReglaUnicaTests
{
    // El pedido es de marzo; la corrida, de noviembre (y las fechas de auditoria las pone el reloj real).
    private static readonly DateTime FechaDelPedido = new(2026, 3, 20, 12, 0, 0);
    private static readonly DateTime Ahora          = new(2026, 11, 20, 12, 0, 0);

    private static CalculateSponsorBonusHandler Handler(AppDbContext db)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(Ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("admin");
        return new CalculateSponsorBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static async Task<AppDbContext> AltaVipAsync(string orderId = "ORD-ALTA", DateTime? fecha = null)
    {
        var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "NEW", FirstName = "Nuevo", LastName = "Miembro", MemberType = MemberType.Ambassador,
            EnrollDate = FechaDelPedido, Country = "US", SponsorMemberId = "SPON", CreatedBy = "t",
        });
        db.Products.Add(new Product
        {
            Id = "P-VIP", Name = "VIP", Description = "", ImageUrl = "", MonthlyFee = 80, SetupFee = 0,
            MembershipLevelId = 2, IsActive = true, CreatedBy = "t",
        });
        AgregarPedido(db, orderId, fecha ?? FechaDelPedido);
        await db.SaveChangesAsync();
        return db;
    }

    private static void AgregarPedido(AppDbContext db, string orderId, DateTime fecha)
    {
        db.Orders.Add(new Orders
        {
            Id = orderId, MemberId = "NEW", OrderNo = orderId, TotalAmount = 100, Status = OrderStatus.Completed,
            OrderDate = fecha, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = orderId, ProductId = "P-VIP", Quantity = 1, UnitPrice = 80, CreatedBy = "t" });
    }

    private static CommissionType MemberBonusVip(decimal? amountPromo = null) => new()
    {
        Id = 20, Name = "Member Bonus - VIP", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true,
        LevelNo = 2, Amount = 20m, AmountPromo = amountPromo, PaymentDelayDays = 4, CreatedBy = "t",
    };

    [Fact]
    public async Task Con_un_Builder_del_mismo_nivel_paga_el_Member_Bonus_de_categoria_1()
    {
        await using var db = await AltaVipAsync();
        // El Builder VIP (categoria 6, mismo LevelNo) va primero: antes el FirstOrDefault sin categoria lo tomaba.
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 5, Name = "Builder Bonus VIP", CommissionCategoryId = 6, IsActive = true, IsSponsorBonus = true,
            LevelNo = 2, LifeTimeRank = 99, Amount = 25m, PaymentDelayDays = 4, CreatedBy = "t",
        });
        db.CommissionTypes.Add(MemberBonusVip());
        await db.SaveChangesAsync();

        var r = await Handler(db).Handle(new CalculateSponsorBonusCommand("NEW", "ORD-ALTA"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var alSponsor = db.CommissionEarnings.Where(e => e.BeneficiaryMemberId == "SPON").ToList();
        alSponsor.Should().ContainSingle(e => e.CommissionTypeId == 20 && e.Amount == 20m);
        alSponsor.Should().NotContain(e => e.CommissionTypeId == 5, "el sponsor no tiene el rango que pide ese Builder");
    }

    [Fact]
    public async Task La_promo_se_ancla_en_la_fecha_del_pedido_y_no_en_la_de_la_corrida()
    {
        await using var db = await AltaVipAsync();
        db.CommissionTypes.Add(MemberBonusVip());
        db.CorporatePromos.Add(new CorporatePromo
        {
            Id = "PROMO-MAR", Title = "Marzo", IsActive = true, SponsorBonusMultiplier = 3,
            StartDate = FechaDelPedido.AddDays(-5), EndDate = FechaDelPedido.AddDays(5), CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        await Handler(db).Handle(new CalculateSponsorBonusCommand("NEW", "ORD-ALTA"), CancellationToken.None);

        var e = db.CommissionEarnings.Single();
        e.Amount.Should().Be(60m, "la promo de marzo cubre el pedido de marzo aunque se calcule en noviembre");
        e.Notes.Should().Contain("3×").And.Contain("Marzo");
    }

    [Fact]
    public async Task Con_promo_de_producto_paga_el_AmountPromo()
    {
        await using var db = await AltaVipAsync();
        db.CommissionTypes.Add(MemberBonusVip(amountPromo: 55m));
        PromoDeProducto(db);
        await db.SaveChangesAsync();

        await Handler(db).Handle(new CalculateSponsorBonusCommand("NEW", "ORD-ALTA"), CancellationToken.None);

        db.CommissionEarnings.Single().Amount.Should().Be(55m);
    }

    [Fact]
    public async Task Con_promo_de_producto_y_AmountPromo_nulo_paga_el_monto_estandar()
    {
        await using var db = await AltaVipAsync();
        db.CommissionTypes.Add(MemberBonusVip(amountPromo: null));
        PromoDeProducto(db);
        await db.SaveChangesAsync();

        await Handler(db).Handle(new CalculateSponsorBonusCommand("NEW", "ORD-ALTA"), CancellationToken.None);

        db.CommissionEarnings.Single().Amount.Should().Be(20m, "nunca 0: sin AmountPromo se paga el estandar");
    }

    [Fact]
    public async Task Un_pedido_de_renovacion_no_paga_Sponsor_Bonus()
    {
        await using var db = await AltaVipAsync();
        db.CommissionTypes.Add(MemberBonusVip());
        AgregarPedido(db, "ORD-RENOV", FechaDelPedido.AddMonths(1));
        await db.SaveChangesAsync();

        var r = await Handler(db).Handle(new CalculateSponsorBonusCommand("NEW", "ORD-RENOV"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.RecordsCreated.Should().Be(0);
        db.CommissionEarnings.Should().BeEmpty();
    }

    private static void PromoDeProducto(AppDbContext db)
    {
        db.CorporatePromos.Add(new CorporatePromo
        {
            Id = "PROMO-PROD", Title = "Producto", IsActive = true,
            StartDate = FechaDelPedido.AddDays(-5), EndDate = FechaDelPedido.AddDays(5), CreatedBy = "t",
        });
        var regla = new ProductCommissionPromo { ProductId = "P-VIP", TriggerSponsorBonus = true, CreatedBy = "t" };
        db.ProductCommissionPromos.Add(regla);
        db.Entry(regla).Property("CorporatePromoId1").CurrentValue = "PROMO-PROD";
    }
}
