using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.CardRouting;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Constants;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.CardRouting;

/// <summary>
/// Quién rutea los cobros con tarjeta en el admin (GlobalParameters Billing.CardRouting): sin fila es Spreedly, solo
/// SuperAdmin cambia, cada cambio deja historial en AuditTracking, guardar borra la caché de los routers y un modo
/// que no es Spreedly ni Rules es 400.
/// </summary>
public class AdminCardRoutingControllerTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 20, 15, 0);

    private static (AdminCardRoutingController Ctrl, Mock<ICacheService> Cache) Build(AppDbContext db)
    {
        var user = new Mock<ICurrentUserService>();
        user.Setup(u => u.Email).Returns("super@x.com");
        user.Setup(u => u.UserId).Returns("super-1");
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(c => c.Now).Returns(Now);
        var cache = new Mock<ICacheService>();

        var ctrl = new AdminCardRoutingController(db, user.Object, clock.Object, cache.Object,
            NullLogger<AdminCardRoutingController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        return (ctrl, cache);
    }

    private static CardRoutingDto Datos(IActionResult r)
        => r.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<ApiResponse<CardRoutingDto>>().Which.Data!;

    [Fact]
    public async Task Sin_fila_lee_Spreedly()
    {
        await using var db = InMemoryDbHelper.Create();

        var d = Datos(await Build(db).Ctrl.Get(default));

        d.Mode.Should().Be("Spreedly");
        d.LastUpdateDate.Should().BeNull();
    }

    [Fact]
    public async Task Un_valor_ilegible_se_lee_como_Spreedly()
    {
        await using var db = InMemoryDbHelper.Create();
        db.GlobalParameters.Add(new GlobalParameter { Key = RuteoDeTarjeta.Clave, Value = "basura", CreatedBy = "seed", CreationDate = Now });
        await db.SaveChangesAsync();

        Datos(await Build(db).Ctrl.Get(default)).Mode.Should().Be("Spreedly");
    }

    [Fact]
    public async Task Guardar_crea_la_fila_audita_y_borra_la_cache()
    {
        await using var db = InMemoryDbHelper.Create();
        var (ctrl, cache) = Build(db);

        var d = Datos(await ctrl.Update(new UpdateCardRoutingRequest { Mode = " rules " }, default));

        d.Mode.Should().Be("Rules");
        d.LastUpdateBy.Should().Be("super@x.com");
        (await db.GlobalParameters.SingleAsync(p => p.Key == RuteoDeTarjeta.Clave)).Value.Should().Be("Rules");
        var audit = await db.AuditTracking.SingleAsync();
        audit.EntityName.Should().Be(nameof(GlobalParameter));
        audit.Action.Should().Be("Create");
        audit.NewValues.Should().Contain("Billing.CardRouting").And.Contain("Rules");
        audit.ChangedBy.Should().Be("super-1");
        cache.Verify(c => c.RemoveAsync(CacheKeys.BillingCardRouting, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cambiar_de_Spreedly_a_Rules_y_volver_deja_dos_updates_con_el_valor_anterior()
    {
        await using var db = InMemoryDbHelper.Create();
        db.GlobalParameters.Add(new GlobalParameter { Key = RuteoDeTarjeta.Clave, Value = "Spreedly", CreatedBy = "migracion", CreationDate = Now });
        await db.SaveChangesAsync();
        var (ctrl, cache) = Build(db);

        await ctrl.Update(new UpdateCardRoutingRequest { Mode = "Rules" }, default);
        await ctrl.Update(new UpdateCardRoutingRequest { Mode = "Spreedly" }, default);

        var audits = await db.AuditTracking.OrderBy(a => a.Id).ToListAsync();
        audits.Should().HaveCount(2).And.OnlyContain(a => a.Action == "Update");
        audits[0].OldValues.Should().Contain("Spreedly");
        audits[0].NewValues.Should().Contain("Rules");
        audits[1].OldValues.Should().Contain("Rules");
        (await db.GlobalParameters.SingleAsync()).Value.Should().Be("Spreedly");
        cache.Verify(c => c.RemoveAsync(CacheKeys.BillingCardRouting, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Guardar_el_mismo_valor_no_deja_historial()
    {
        await using var db = InMemoryDbHelper.Create();
        db.GlobalParameters.Add(new GlobalParameter { Key = RuteoDeTarjeta.Clave, Value = "Spreedly", CreatedBy = "migracion", CreationDate = Now });
        await db.SaveChangesAsync();

        Datos(await Build(db).Ctrl.Update(new UpdateCardRoutingRequest { Mode = "Spreedly" }, default)).Mode.Should().Be("Spreedly");

        (await db.AuditTracking.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("MLM")]
    [InlineData("true")]
    public async Task Un_modo_invalido_es_400_y_no_guarda_nada(string? modo)
    {
        await using var db = InMemoryDbHelper.Create();
        var (ctrl, cache) = Build(db);

        var r = await ctrl.Update(new UpdateCardRoutingRequest { Mode = modo }, default);

        r.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<ApiResponse<CardRoutingDto>>()
         .Which.ErrorCode.Should().Be(AdminCardRoutingController.InvalidModeCode);
        (await db.GlobalParameters.CountAsync()).Should().Be(0);
        (await db.AuditTracking.CountAsync()).Should().Be(0);
        cache.Verify(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Leer_es_de_administracion_y_cambiar_solo_de_SuperAdmin()
    {
        typeof(AdminCardRoutingController).GetCustomAttribute<AuthorizeAttribute>()!.Roles!.Split(',')
            .Should().BeEquivalentTo(AppRoles.SuperAdmin, AppRoles.Admin, AppRoles.BillingManager);
        typeof(AdminCardRoutingController).GetMethod(nameof(AdminCardRoutingController.Update))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Roles.Should().Be(AppRoles.SuperAdmin);
    }
}
