using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Events;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SignupAPI.Jobs;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Services;

/// <summary>
/// Member Bonus y Builder Bonus con una sola regla en el alta y en el barrido: las promociones (la de producto
/// con AmountPromo y el multiplicador de la promo corporativa) se resuelven igual en los dos y se anclan en la
/// fecha del pedido de alta; con AmountPromo nulo se paga el estandar. El barrido solo mira pedidos de alta
/// (no renovaciones) y toma la linea del nodo vigente del patrocinador.
/// </summary>
public class BonoDePatrocinioReglaUnicaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27, 12, 0, 0);

    private sealed class Reloj : MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider
    {
        public DateTime Now => Ahora;
        public DateTime UtcNow => Ahora;
    }

    private static async Task<AppDbContext> AltaEliteAsync(DateTime? fechaDelPedido = null, decimal? amountPromo = null)
    {
        var db = InMemoryDbHelper.Create();
        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "MBR-NEW", FirstName = "Nuevo", LastName = "Miembro",
            Country = "US", SponsorMemberId = "AMB-SPONSOR", EnrollDate = fechaDelPedido ?? Ahora, CreatedBy = "t",
        });
        db.Products.Add(new Product
        {
            Id = "prod-elite", Name = "Elite", Description = "Elite", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m,
            MembershipLevelId = 3, QualificationPoins = 6, IsActive = true, CreatedBy = "t",
        });
        Pedido(db, "order-1", fechaDelPedido ?? Ahora);
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 2, Name = "Member Bonus - Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true,
            LevelNo = 3, Amount = 40m, AmountPromo = amountPromo, PaymentDelayDays = 4, CreatedBy = "t",
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static void Pedido(AppDbContext db, string id, DateTime fecha)
    {
        db.Orders.Add(new Orders
        {
            Id = id, MemberId = "MBR-NEW", OrderNo = id, TotalAmount = 99m, Status = OrderStatus.Completed,
            OrderDate = fecha, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = id, ProductId = "prod-elite", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
    }

    private static void PromoDeProducto(AppDbContext db, DateTime desde, DateTime hasta)
    {
        db.CorporatePromos.Add(new CorporatePromo { Id = "PROMO-PROD", Title = "Producto", IsActive = true, StartDate = desde, EndDate = hasta, CreatedBy = "t" });
        var regla = new ProductCommissionPromo { ProductId = "prod-elite", TriggerSponsorBonus = true, CreatedBy = "t" };
        db.ProductCommissionPromos.Add(regla);
        db.Entry(regla).Property("CorporatePromoId1").CurrentValue = "PROMO-PROD";
    }

    private static SponsorBonusService Alta(AppDbContext db) =>
        new(db, new BuilderBonusSoloCalificadosTests.Calificacion());

    private static BuilderBonusSweepJob Barrido(AppDbContext db) =>
        new(db, new Reloj(), NullLogger<BuilderBonusSweepJob>.Instance, new BuilderBonusSoloCalificadosTests.Calificacion());

    [Fact]
    public async Task En_el_alta_promo_de_producto_con_AmountPromo_nulo_paga_el_estandar()
    {
        await using var db = await AltaEliteAsync(amountPromo: null);
        PromoDeProducto(db, Ahora.AddDays(-1), Ahora.AddDays(1));
        await db.SaveChangesAsync();

        await Alta(db).ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        db.CommissionEarnings.Single().Amount.Should().Be(40m, "antes calculaba 0 y no pagaba");
    }

    [Fact]
    public async Task En_el_alta_el_multiplicador_de_la_promo_corporativa_tambien_aplica()
    {
        await using var db = await AltaEliteAsync();
        db.CorporatePromos.Add(new CorporatePromo
        {
            Id = "PROMO-X2", Title = "Doble", IsActive = true, SponsorBonusMultiplier = 2,
            StartDate = Ahora.AddDays(-1), EndDate = Ahora.AddDays(1), CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        await Alta(db).ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        db.CommissionEarnings.Single().Amount.Should().Be(80m, "el barrido ya pagaba 2x; el alta pagaba el estandar");
    }

    [Fact]
    public async Task En_el_alta_la_promo_se_ancla_en_la_fecha_del_pedido()
    {
        // Pedido del dia 20 (promo vigente), activado el 27 cuando la promo ya termino (pago por cripto).
        await using var db = await AltaEliteAsync(fechaDelPedido: Ahora.AddDays(-7), amountPromo: 70m);
        PromoDeProducto(db, Ahora.AddDays(-10), Ahora.AddDays(-5));
        await db.SaveChangesAsync();

        await Alta(db).ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        db.CommissionEarnings.Single().Amount.Should().Be(70m);
    }

    [Fact]
    public async Task El_barrido_usa_la_promo_de_producto_igual_que_el_alta()
    {
        await using var db = await AltaEliteAsync(amountPromo: 70m);
        PromoDeProducto(db, Ahora.AddDays(-1), Ahora.AddDays(1));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Single().Amount.Should().Be(70m, "antes el barrido ignoraba AmountPromo");
    }

    [Fact]
    public async Task El_barrido_no_paga_Sponsor_Bonus_por_una_renovacion()
    {
        // El alta fue hace dos meses (fuera de la ventana del barrido) y ya pago; la renovacion de hace 2 dias
        // lleva el mismo producto Elite y quedo Completed.
        await using var db = await AltaEliteAsync(fechaDelPedido: Ahora.AddMonths(-2));
        Pedido(db, "order-renov", Ahora.AddDays(-2));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Where(e => e.SourceOrderId == "order-renov").Should().BeEmpty();
    }

    [Fact]
    public async Task El_barrido_toma_la_linea_del_nodo_vigente_del_patrocinador()
    {
        await using var db = await AltaEliteAsync();
        db.RankDefinitions.Add(new RankDefinition { Id = 1, Name = "Gold", SortOrder = 2, CreatedBy = "t" });
        db.MemberRankHistories.AddRange(
            new MemberRankHistory { MemberId = "AMB-TOP", RankDefinitionId = 1, AchievedAt = Ahora.AddMonths(-1), CreatedBy = "t" },
            new MemberRankHistory { MemberId = "AMB-OLD", RankDefinitionId = 1, AchievedAt = Ahora.AddMonths(-1), CreatedBy = "t" });
        db.CommissionTypes.Add(new CommissionType
        {
            Id = 48, Name = "Builder Bonus Elite – Gold", CommissionCategoryId = 6, IsActive = true, IsSponsorBonus = true,
            LevelNo = 3, LifeTimeRank = 2, Amount = 20m, PaymentDelayDays = 4, CreatedBy = "t",
        });
        // El patrocinador tiene dos nodos vivos: el viejo bajo AMB-OLD y el vigente (mas reciente) bajo AMB-TOP.
        db.GenealogyTree.Add(new GenealogyEntity { Id = "a-viejo", MemberId = "AMB-SPONSOR", HierarchyPath = "/AMB-OLD/AMB-SPONSOR/", Level = 2, CreatedBy = "t" });
        await db.SaveChangesAsync();
        await Task.Delay(20);
        db.GenealogyTree.Add(new GenealogyEntity { Id = "z-nuevo", MemberId = "AMB-SPONSOR", HierarchyPath = "/AMB-TOP/AMB-SPONSOR/", Level = 2, CreatedBy = "t" });
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        var builder = db.CommissionEarnings.Where(e => e.CommissionTypeId == 48).ToList();
        builder.Should().ContainSingle().Which.BeneficiaryMemberId.Should().Be("AMB-TOP");
    }
}
