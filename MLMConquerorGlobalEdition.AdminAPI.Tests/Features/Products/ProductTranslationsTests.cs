using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.Products;
using MLMConquerorGlobalEdition.AdminAPI.Services;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.SharedKernel;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.Products;

/// <summary>
/// La descripcion de un producto en otros idiomas desde el admin: solo los ocho idiomas que no son ingles,
/// HTML saneado como la descripcion del producto, y al guardar o borrar se olvida la cache del alta.
/// </summary>
public class ProductTranslationsTests
{
    private static readonly DateTime Ahora = new(2026, 11, 30, 8, 0, 0);

    private static (ProductsController Ctrl, Mock<ICacheService> Cache) Crear(MLMConquerorGlobalEdition.Repository.Context.AppDbContext db)
    {
        var cache = new Mock<ICacheService>();
        var ctrl = new ProductsController(db, new HtmlSanitizerService(), cache.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin-prueba") }, "Test"))
                }
            }
        };
        return (ctrl, cache);
    }

    private static async Task<MLMConquerorGlobalEdition.Repository.Context.AppDbContext> ConProductoAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Travel Advantage Elite", Description = "<p>English</p>", ImageUrl = "", MonthlyFee = 1, SetupFee = 1,
            IsActive = true, CreatedBy = "seed", CreationDate = Ahora, LastUpdateDate = Ahora
        });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Guarda_la_traduccion_saneada_y_olvida_la_cache_del_alta()
    {
        await using var db = await ConProductoAsync();
        var (ctrl, cache) = Crear(db);

        var r = await ctrl.UpsertTranslation("ELITE", "ES",
            new UpsertProductTranslationRequest { Description = "<p>Hola</p><script>alert(1)</script>" });

        r.Should().BeOfType<OkObjectResult>();
        var fila = await db.ProductTranslations.SingleAsync();
        fila.LanguageCode.Should().Be("es");
        fila.Description.Should().Contain("<p>Hola</p>").And.NotContain("script");
        fila.CreatedBy.Should().Be("admin-prueba");
        cache.Verify(c => c.RemoveAsync(CacheKeys.SignupProductTranslations, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Guardar_otra_vez_el_mismo_idioma_actualiza_la_fila()
    {
        await using var db = await ConProductoAsync();
        var (ctrl, _) = Crear(db);

        await ctrl.UpsertTranslation("ELITE", "pt", new UpsertProductTranslationRequest { Description = "<p>Um</p>" });
        await ctrl.UpsertTranslation("ELITE", "pt", new UpsertProductTranslationRequest { Description = "<p>Dois</p>" });

        (await db.ProductTranslations.SingleAsync()).Description.Should().Be("<p>Dois</p>");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    [InlineData("kr")]
    public async Task Solo_acepta_los_ocho_idiomas_que_no_son_ingles(string idioma)
    {
        await using var db = await ConProductoAsync();
        var (ctrl, _) = Crear(db);

        var r = await ctrl.UpsertTranslation("ELITE", idioma, new UpsertProductTranslationRequest { Description = "<p>x</p>" });

        r.Should().BeOfType<BadRequestObjectResult>();
        (await db.ProductTranslations.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Una_descripcion_vacia_se_rechaza_y_un_producto_que_no_existe_da_404()
    {
        await using var db = await ConProductoAsync();
        var (ctrl, _) = Crear(db);

        (await ctrl.UpsertTranslation("ELITE", "fr", new UpsertProductTranslationRequest { Description = "<script>x</script>" }))
            .Should().BeOfType<BadRequestObjectResult>("lo que queda tras sanear esta vacio");
        (await ctrl.UpsertTranslation("NO-EXISTE", "fr", new UpsertProductTranslationRequest { Description = "<p>x</p>" }))
            .Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task Borrar_la_traduccion_vuelve_al_ingles_y_olvida_la_cache()
    {
        await using var db = await ConProductoAsync();
        var (ctrl, cache) = Crear(db);
        await ctrl.UpsertTranslation("ELITE", "de", new UpsertProductTranslationRequest { Description = "<p>Hallo</p>" });

        var r = await ctrl.DeleteTranslation("ELITE", "de");

        r.Should().BeOfType<OkObjectResult>();
        (await db.ProductTranslations.CountAsync()).Should().Be(0);
        cache.Verify(c => c.RemoveAsync(CacheKeys.SignupProductTranslations, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Lista_las_traducciones_del_producto()
    {
        await using var db = await ConProductoAsync();
        var (ctrl, _) = Crear(db);
        await ctrl.UpsertTranslation("ELITE", "it", new UpsertProductTranslationRequest { Description = "<p>Ciao</p>" });
        await ctrl.UpsertTranslation("ELITE", "es", new UpsertProductTranslationRequest { Description = "<p>Hola</p>" });

        var r = await ctrl.GetTranslations("ELITE");

        var ok = r.Should().BeOfType<OkObjectResult>().Subject;
        var lista = ok.Value.Should().BeOfType<ApiResponse<List<ProductTranslationDto>>>().Subject.Data!;
        lista.Select(t => t.LanguageCode).Should().Equal("es", "it");
    }
}
