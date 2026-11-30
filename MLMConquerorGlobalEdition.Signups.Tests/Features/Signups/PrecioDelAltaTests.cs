using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Commands.SelectProducts;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetProducts;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// Decision de Nick: el alta cobra SetupFee + MonthlyFee (alta + primera mensualidad). La pantalla muestra
/// ese TOTAL con su desglose; antes mostraba solo el SetupFee (o la mensualidad si no habia alta) y el
/// pedido sumaba las dos cosas: Elite se veia en 239,97 y se cobraba 359,94.
/// </summary>
public class PrecioDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 29, 10, 0, 0);

    private static Product Producto(string id, decimal alta, decimal mensual, int? nivel, bool membresia = true) => new()
    {
        Id = id, Name = $"Producto {id}", Description = "d", ImageUrl = "i", SetupFee = alta, MonthlyFee = mensual,
        MembershipLevelId = nivel, JoinPageMembership = membresia, CorporateFee = !membresia, IsActive = true,
        CreatedBy = "seed", CreationDate = Ahora, LastUpdateDate = Ahora
    };

    private static GetProductsHandler Catalogo(MLMConquerorGlobalEdition.Repository.Context.AppDbContext db)
    {
        var cache = new Mock<ICacheService>();
        cache.Setup(c => c.GetAsync<List<ProductDto>>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ReturnsAsync((List<ProductDto>?)null);
        return new GetProductsHandler(db, cache.Object);
    }

    [Fact]
    public async Task El_catalogo_del_alta_da_el_total_y_su_desglose()
    {
        await using var db = InMemoryDbHelper.Create();
        db.Products.Add(Producto("ELITE", 239.97m, 119.97m, 3));
        db.Products.Add(Producto("VIP", 0m, 40m, 2));
        await db.SaveChangesAsync();

        var r = await Catalogo(db).Handle(new GetProductsQuery(), default);

        var elite = r.Value!.Single(p => p.Id == "ELITE");
        elite.SetupFee.Should().Be(239.97m);
        elite.MonthlyFee.Should().Be(119.97m);
        elite.Price.Should().Be(359.94m, "lo que se cobra hoy: alta + primera mensualidad");

        var vip = r.Value!.Single(p => p.Id == "VIP");
        vip.Price.Should().Be(40m);
        vip.SetupFee.Should().Be(0m);
        vip.MonthlyFee.Should().Be(40m);
    }

    [Fact]
    public async Task Con_productos_por_pais_tambien_da_el_total()
    {
        await using var db = InMemoryDbHelper.Create();
        db.Countries.Add(new global::MLMConquerorGlobalEdition.Domain.Entities.General.Country
        {
            Id = 7, Iso2 = "US", Iso3 = "USA", NameEn = "United States", NameNative = "United States",
            DefaultLanguageCode = "en", FlagEmoji = "x", IsActive = true, CreatedBy = "seed", CreationDate = Ahora
        });
        db.Products.Add(Producto("TURBO", 489.94m, 119.97m, 4));
        db.CountryProducts.Add(new global::MLMConquerorGlobalEdition.Domain.Entities.General.CountryProduct
        {
            CountryId = 7, ProductId = "TURBO", IsActive = true, CreatedBy = "seed", CreationDate = Ahora
        });
        await db.SaveChangesAsync();

        var r = await Catalogo(db).Handle(new GetProductsQuery("US"), default);

        var turbo = r.Value!.Single();
        turbo.Price.Should().Be(609.91m);
        turbo.SetupFee.Should().Be(489.94m);
        turbo.MonthlyFee.Should().Be(119.97m);
    }

    [Fact]
    public async Task El_precio_que_se_muestra_es_el_que_suma_el_pedido()
    {
        await using var db = InMemoryDbHelper.Create();
        db.Products.Add(Producto("ELITE", 239.97m, 119.97m, 3));
        db.Products.Add(Producto("LIFE", 99m, 0m, 1, membresia: false));
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "AMB-1", Email = "a@b.c", FirstName = "A", LastName = "B", Country = "US",
            MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Pending, EnrollDate = Ahora, CreatedBy = "t"
        });
        db.Orders.Add(new Orders
        {
            Id = "ORD-1", MemberId = "AMB-1", Status = OrderStatus.Pending, OrderDate = Ahora, CreatedBy = "t"
        });
        await db.SaveChangesAsync();

        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(c => c.Now).Returns(Ahora);
        (await new SelectProductsHandler(db, reloj.Object)
            .Handle(new SelectProductsCommand("ORD-1", new SelectProductsRequest { ProductIds = ["ELITE", "LIFE"] }), default))
            .IsSuccess.Should().BeTrue();

        var mostrado = (await Catalogo(db).Handle(new GetProductsQuery(), default)).Value!.ToList();
        var lineas = await db.OrderDetails.AsNoTracking().ToListAsync();

        foreach (var linea in lineas)
            linea.UnitPrice.Should().Be(mostrado.Single(p => p.Id == linea.ProductId).Price);
        (await db.Orders.AsNoTracking().SingleAsync()).TotalAmount.Should().Be(mostrado.Sum(p => p.Price));
    }

    // ── Pantallas ───────────────────────────────────────────────────────────

    private static string Pagina(string nombre)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        dir.Should().NotBeNull();
        return File.ReadAllText(Path.Combine(dir!.FullName, "MLMConquerorGlobalEdition.Signups.Client", "Pages", nombre));
    }

    [Theory]
    [InlineData("Signup.razor")]
    [InlineData("MemberJoin.razor")]
    public void La_pantalla_muestra_el_desglose_alta_mas_primera_mensualidad(string pagina)
    {
        var texto = Pagina(pagina);

        texto.Should().Contain("SetupFee", "el modelo del producto trae el alta");
        texto.Should().Contain("MonthlyFee", "y la mensualidad");
        // El texto "First month" ya no esta escrito en la pagina: sale de los recursos (nueve idiomas).
        texto.Should().Contain("Signup.Membership.FirstMonthOnly", "el desglose nombra la primera mensualidad");
        texto.Should().Contain("Signup.Summary.FirstMonth", "tambien el resumen del pedido");
        texto.Should().NotContain("Monto(p.Price) / month",
            "el total de hoy no es una mensualidad: la mensualidad es MonthlyFee");
        texto.Should().NotContain("Monto(selectedProduct.Price)/mo",
            "el recurrente mensual es MonthlyFee, no el total de hoy");
    }
}
