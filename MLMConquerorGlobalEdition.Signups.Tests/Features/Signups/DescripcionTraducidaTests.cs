using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Repository.Migrations.Infraestructura;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetProducts;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// Decision de Nick (30-nov-2026): quien no lee ingles tiene que saber que compra. La descripcion de cada
/// producto sale en el idioma de la pagina del alta si tiene traduccion (ProductTranslations); si no, en
/// ingles. El nombre no se traduce.
/// </summary>
public class DescripcionTraducidaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 30, 8, 0, 0);

    private static Product Producto(string id) => new()
    {
        Id = id, Name = $"Producto {id}", Description = $"<p>English {id}</p>", ImageUrl = "i", SetupFee = 10m, MonthlyFee = 5m,
        JoinPageMembership = true, IsActive = true, CreatedBy = "seed", CreationDate = Ahora, LastUpdateDate = Ahora
    };

    private static ProductTranslation Traduccion(string id, string lang, string html) => new()
    {
        ProductId = id, LanguageCode = lang, Description = html, CreatedBy = "seed", CreationDate = Ahora
    };

    private static async Task<MLMConquerorGlobalEdition.Repository.Context.AppDbContext> CatalogoAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.Products.AddRange(Producto("ELITE"), Producto("VIP"));
        db.ProductTranslations.AddRange(
            Traduccion("ELITE", "es", "<p>Español ELITE</p>"),
            Traduccion("ELITE", "ko", "<p>한국어 ELITE</p>"),
            Traduccion("VIP", "pt", "<p>Português VIP</p>"));
        await db.SaveChangesAsync();
        return db;
    }

    private static GetProductsHandler Handler(MLMConquerorGlobalEdition.Repository.Context.AppDbContext db, Mock<ICacheService>? cache = null)
    {
        cache ??= new Mock<ICacheService>();
        return new GetProductsHandler(db, cache.Object);
    }

    [Theory]
    [InlineData("es-ES")]
    [InlineData("es-MX")]
    [InlineData("es")]
    public async Task La_descripcion_sale_en_el_idioma_de_la_pagina(string idioma)
    {
        await using var db = await CatalogoAsync();

        var r = await Handler(db).Handle(new GetProductsQuery(null, idioma), default);

        var elite = r.Value!.Single(p => p.Id == "ELITE");
        elite.Description.Should().Be("<p>Español ELITE</p>");
        elite.Name.Should().Be("Producto ELITE", "el nombre no se traduce");
        elite.Price.Should().Be(15m);
    }

    [Fact]
    public async Task Un_producto_sin_traduccion_en_ese_idioma_sale_en_ingles()
    {
        await using var db = await CatalogoAsync();

        var r = await Handler(db).Handle(new GetProductsQuery(null, "es-ES"), default);

        r.Value!.Single(p => p.Id == "VIP").Description.Should().Be("<p>English VIP</p>");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("en-US")]
    [InlineData("ru-RU")]
    public async Task En_ingles_o_en_un_idioma_que_no_es_de_los_nueve_sale_la_del_producto(string? idioma)
    {
        await using var db = await CatalogoAsync();

        var r = await Handler(db).Handle(new GetProductsQuery(null, idioma), default);

        r.Value!.Single(p => p.Id == "ELITE").Description.Should().Be("<p>English ELITE</p>");
    }

    [Fact]
    public async Task Los_codigos_de_la_aplicacion_kr_y_ge_tambien_valen()
    {
        await using var db = await CatalogoAsync();

        var r = await Handler(db).Handle(new GetProductsQuery(null, "ko-KR"), default);

        r.Value!.Single(p => p.Id == "ELITE").Description.Should().Be("<p>한국어 ELITE</p>");
        IdiomasDeProducto.Normalizar("kr").Should().Be("ko");
        IdiomasDeProducto.Normalizar("ge").Should().Be("ka");
        IdiomasDeProducto.Normalizar("ka-GE").Should().Be("ka");
        IdiomasDeProducto.Normalizar("en").Should().BeNull();
        IdiomasDeProducto.Traducibles.Should().Equal("es", "pt", "fr", "de", "zh", "it", "ko", "ka");
    }

    [Fact]
    public async Task La_lista_de_la_cache_no_se_modifica_al_traducir()
    {
        await using var db = await CatalogoAsync();
        var enCache = new List<ProductDto> { new() { Id = "ELITE", Name = "Producto ELITE", Description = "<p>English ELITE</p>" } };
        var cache = new Mock<ICacheService>();
        cache.Setup(c => c.GetAsync<List<ProductDto>>(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(enCache);

        var r = await Handler(db, cache).Handle(new GetProductsQuery(null, "es-ES"), default);

        r.Value!.Single().Description.Should().Be("<p>Español ELITE</p>");
        enCache.Single().Description.Should().Be("<p>English ELITE</p>", "la cache en memoria la comparten todos los idiomas");
    }

    [Fact]
    public async Task Las_traducciones_se_leen_de_la_cache_con_su_clave()
    {
        await using var db = await CatalogoAsync();
        var cache = new Mock<ICacheService>();
        cache.Setup(c => c.GetAsync<List<GetProductsHandler.DescripcionTraducida>>(CacheKeys.SignupProductTranslations, It.IsAny<CancellationToken>()))
             .ReturnsAsync(new List<GetProductsHandler.DescripcionTraducida> { new("ELITE", "es", "<p>De la cache</p>") });

        var r = await Handler(db, cache).Handle(new GetProductsQuery(null, "es-ES"), default);

        r.Value!.Single(p => p.Id == "ELITE").Description.Should().Be("<p>De la cache</p>");
    }

    // ── Las traducciones iniciales (migracion TraduccionesDeProducto) ────────

    [Fact]
    public void Los_seis_productos_llevan_los_ocho_idiomas_con_todos_sus_textos()
    {
        TraduccionesInicialesDeProducto.Productos.Should().HaveCount(6);
        foreach (var p in TraduccionesInicialesDeProducto.Productos)
        {
            p.Textos.Keys.Should().BeEquivalentTo(IdiomasDeProducto.Traducibles, p.Id);
            var huecos = System.Text.RegularExpressions.Regex.Matches(p.Plantilla, @"\{\d+\}").Count;
            foreach (var (idioma, textos) in p.Textos)
            {
                textos.Should().HaveCount(huecos, $"{p.Id} {idioma}");
                textos.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t), $"{p.Id} {idioma}");
                var html = TraduccionesInicialesDeProducto.Html(p, idioma);
                html.Should().NotMatchRegex(@"\{\d+\}", $"{p.Id} {idioma}");
                html.Should().NotContain("English");
            }
        }
    }

    [Fact]
    public void El_sql_escapa_las_comillas_y_solo_inserta_si_el_ingles_es_el_traducido()
    {
        var sql = TraduccionesInicialesDeProducto.Sql();

        System.Text.RegularExpressions.Regex.Matches(sql, "INSERT INTO").Count.Should().Be(48);
        sql.Should().Contain("d''offres", "las comillas del frances van dobladas");
        sql.Should().Contain("HASHBYTES('SHA2_256', p.[Description]) = 0x");
        sql.Should().Contain("NOT EXISTS");
        sql.Should().Contain("AT TIME ZONE 'Eastern Standard Time'", "las fechas van en hora de Nueva York");
        sql.Should().NotContain("SYSDATETIME(),");
    }
}
