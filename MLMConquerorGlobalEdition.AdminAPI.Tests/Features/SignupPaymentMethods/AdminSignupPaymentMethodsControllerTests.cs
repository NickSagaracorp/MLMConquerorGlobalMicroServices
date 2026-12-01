using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.SignupPaymentMethods;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Constants;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.SignupPaymentMethods;

/// <summary>
/// Métodos de pago del alta en el admin: los tres GlobalParameters Signup.*, solo SuperAdmin cambia, cada valor
/// que cambia deja historial, guardar borra la caché del alta, y el estado real se le pregunta a SignupAPI.
/// </summary>
public class AdminSignupPaymentMethodsControllerTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 19, 30, 0);

    private sealed class Respuesta(HttpStatusCode codigo, string cuerpo) : HttpMessageHandler
    {
        public HttpRequestMessage? Peticion { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Peticion = request;
            return Task.FromResult(new HttpResponseMessage(codigo)
            {
                Content = new StringContent(cuerpo, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class Caido : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new HttpRequestException("connection refused");
    }

    private static IHttpClientFactory Fabrica(HttpMessageHandler h)
    {
        var f = new Mock<IHttpClientFactory>();
        f.Setup(x => x.CreateClient("SignupApi")).Returns(new HttpClient(h) { BaseAddress = new Uri("https://signup.pruebas/") });
        return f.Object;
    }

    private static (AdminSignupPaymentMethodsController Ctrl, Mock<ICacheService> Cache) Build(
        AppDbContext db, IHttpClientFactory? fabrica = null, string? bearer = null)
    {
        var user = new Mock<ICurrentUserService>();
        user.Setup(u => u.Email).Returns("super@x.com");
        user.Setup(u => u.UserId).Returns("super-1");
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(c => c.Now).Returns(Now);
        var cache = new Mock<ICacheService>();
        var ctx = new DefaultHttpContext();
        if (bearer is not null) ctx.Request.Headers.Authorization = bearer;

        var ctrl = new AdminSignupPaymentMethodsController(db, user.Object, clock.Object, cache.Object,
            fabrica ?? Mock.Of<IHttpClientFactory>(), NullLogger<AdminSignupPaymentMethodsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = ctx }
        };
        return (ctrl, cache);
    }

    private static async Task<AppDbContext> ConPaisesAsync()
    {
        var db = InMemoryDbHelper.Create();
        foreach (var iso in new[] { "RU", "KZ", "BY", "US" })
            db.Countries.Add(new Country { Iso2 = iso, Iso3 = iso + "X", NameEn = iso, CreatedBy = "seed", CreationDate = Now });
        await db.SaveChangesAsync();
        return db;
    }

    private static SignupPaymentMethodsDto Datos(IActionResult r)
        => r.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<ApiResponse<SignupPaymentMethodsDto>>().Which.Data!;

    [Fact]
    public async Task Sin_filas_todo_apagado_y_Entrax_solo_en_Rusia()
    {
        await using var db = await ConPaisesAsync();

        var d = Datos(await Build(db).Ctrl.Get(default));

        d.CardEnabled.Should().BeFalse();
        d.EntraxEnabled.Should().BeFalse();
        d.EntraxCountries.Should().Equal("RU");
        d.LastUpdateDate.Should().BeNull();
    }

    [Fact]
    public async Task Guardar_crea_las_tres_filas_normaliza_los_paises_y_borra_la_cache_del_alta()
    {
        await using var db = await ConPaisesAsync();
        var (ctrl, cache) = Build(db);

        var d = Datos(await ctrl.Update(new UpdateSignupPaymentMethodsRequest
        {
            CardEnabled = true, EntraxEnabled = true, EntraxCountries = [" kz", "BY", "kz", ""]
        }, default));

        d.CardEnabled.Should().BeTrue();
        d.EntraxEnabled.Should().BeTrue();
        d.EntraxCountries.Should().Equal("KZ", "BY");
        d.LastUpdateBy.Should().Be("super@x.com");

        var filas = await db.GlobalParameters.ToDictionaryAsync(p => p.Key, p => p.Value);
        filas.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [InterruptoresDePagoDelAlta.ClaveTarjeta]      = "true",
            [InterruptoresDePagoDelAlta.ClaveEntrax]       = "true",
            [InterruptoresDePagoDelAlta.ClavePaisesEntrax] = "KZ,BY"
        });
        (await db.AuditTracking.CountAsync(a => a.EntityName == nameof(GlobalParameter) && a.Action == "Create")).Should().Be(3);
        cache.Verify(c => c.RemoveAsync(CacheKeys.SignupPaymentSwitches, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Solo_lo_que_cambia_deja_historial()
    {
        await using var db = await ConPaisesAsync();
        var (ctrl, _) = Build(db);
        await ctrl.Update(new UpdateSignupPaymentMethodsRequest { CardEnabled = false, EntraxEnabled = false }, default);
        var antes = await db.AuditTracking.CountAsync();

        await ctrl.Update(new UpdateSignupPaymentMethodsRequest { CardEnabled = true, EntraxEnabled = false, EntraxCountries = ["RU"] }, default);

        var nuevas = await db.AuditTracking.Skip(antes).ToListAsync();
        nuevas.Should().ContainSingle();
        nuevas[0].Action.Should().Be("Update");
        nuevas[0].OldValues.Should().Contain("Signup.CardEnabled").And.Contain("false");
        nuevas[0].NewValues.Should().Contain("true");
        nuevas[0].ChangedBy.Should().Be("super-1");
        var tarjeta = await db.GlobalParameters.SingleAsync(p => p.Key == InterruptoresDePagoDelAlta.ClaveTarjeta);
        tarjeta.LastUpdateBy.Should().Be("super@x.com");
        tarjeta.LastUpdateDate.Should().NotBeNull("el contexto la sella al guardar");
    }

    [Fact]
    public async Task Un_pais_que_no_existe_es_400_y_no_guarda_nada()
    {
        await using var db = await ConPaisesAsync();
        var (ctrl, cache) = Build(db);

        var r = await ctrl.Update(new UpdateSignupPaymentMethodsRequest
        {
            CardEnabled = true, EntraxEnabled = true, EntraxCountries = ["RU", "XX"]
        }, default);

        r.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<ApiResponse<SignupPaymentMethodsDto>>()
         .Which.ErrorCode.Should().Be(AdminSignupPaymentMethodsController.InvalidCountriesCode);
        (await db.GlobalParameters.CountAsync()).Should().Be(0);
        cache.Verify(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Leer_es_de_administracion_y_cambiar_solo_de_SuperAdmin()
    {
        typeof(AdminSignupPaymentMethodsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles!.Split(',')
            .Should().BeEquivalentTo(AppRoles.SuperAdmin, AppRoles.Admin, AppRoles.BillingManager);
        typeof(AdminSignupPaymentMethodsController).GetMethod(nameof(AdminSignupPaymentMethodsController.Update))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Roles.Should().Be(AppRoles.SuperAdmin);
    }

    [Fact]
    public async Task El_estado_se_pregunta_a_SignupAPI_con_el_Bearer_del_administrador()
    {
        await using var db = await ConPaisesAsync();
        var signup = new Respuesta(HttpStatusCode.OK, """{"success":true,"data":{"tarjetaEncendida":true}}""");

        var r = await Build(db, Fabrica(signup), bearer: "Bearer token-admin").Ctrl.Status(default);

        r.Should().BeOfType<ContentResult>().Which.Content.Should().Contain("tarjetaEncendida");
        signup.Peticion!.RequestUri!.ToString().Should().Be("https://signup.pruebas/api/v1/signups/payment-options/status");
        signup.Peticion.Headers.Authorization!.ToString().Should().Be("Bearer token-admin");
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK, "")]
    [InlineData(false, HttpStatusCode.Forbidden, "")]
    [InlineData(false, HttpStatusCode.OK, "<html>proxy</html>")]
    public async Task Si_SignupAPI_no_responde_bien_es_502(bool caido, HttpStatusCode codigo, string cuerpo)
    {
        await using var db = await ConPaisesAsync();
        HttpMessageHandler h = caido ? new Caido() : new Respuesta(codigo, cuerpo);

        var r = await Build(db, Fabrica(h)).Ctrl.Status(default);

        var obj = r.Should().BeOfType<ObjectResult>().Subject;
        obj.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
        obj.Value.Should().BeOfType<ApiResponse<EstadoDePagosDelAltaDto>>()
           .Which.ErrorCode.Should().Be(AdminSignupPaymentMethodsController.SignupApiUnavailable);
    }
}
