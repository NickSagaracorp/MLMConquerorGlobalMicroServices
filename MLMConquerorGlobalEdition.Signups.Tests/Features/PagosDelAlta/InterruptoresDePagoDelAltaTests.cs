using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Signup;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.PagosDelAlta;

/// <summary>
/// Los interruptores de pago del alta que fija el admin (GlobalParameters Signup.*): cómo se leen los valores
/// crudos y cómo los lee SignupAPI (caché corta compartida, falla cerrada).
/// </summary>
public class InterruptoresDePagoDelAltaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 30, 19, 0, 0);

    // ── Valores crudos ────────────────────────────────────────────────────────

    [Fact]
    public void Sin_nada_guardado_todo_apagado_y_Entrax_solo_en_Rusia()
    {
        var i = InterruptoresDePagoDelAlta.Desde(new Dictionary<string, string?>());

        i.Should().BeEquivalentTo(InterruptoresDePagoDelAlta.Apagados);
        i.Tarjeta.Should().BeFalse();
        i.Entrax.Should().BeFalse();
        i.PaisesEntrax.Should().Equal("RU");
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("1", false)]
    [InlineData("sí", false)]
    [InlineData(null, false)]
    public void Solo_true_enciende(string? valor, bool encendido)
        => InterruptoresDePagoDelAlta.Encendido(valor).Should().Be(encendido);

    [Fact]
    public void Los_paises_se_normalizan_y_la_basura_se_descarta()
    {
        InterruptoresDePagoDelAlta.Paises("ru, kz;BY").Should().Equal("RU", "KZ", "BY");
        InterruptoresDePagoDelAlta.Paises("RU,ru, RUS, 1A, , x").Should().Equal("RU");
        InterruptoresDePagoDelAlta.Paises("").Should().Equal("RU");
        InterruptoresDePagoDelAlta.Paises(null).Should().Equal("RU");
        InterruptoresDePagoDelAlta.Paises("USA, 12").Should().Equal(new[] { "RU" }, "si nada vale, quedan los de por defecto");
        InterruptoresDePagoDelAlta.TextoDePaises(["kz", " by ", "KZ"]).Should().Be("KZ,BY");
    }

    [Fact]
    public void Entrax_en_el_pais_exige_encendido_y_que_el_pais_este_en_la_lista()
    {
        var encendido = InterruptoresDePagoDelAlta.Desde(new Dictionary<string, string?>
        {
            [InterruptoresDePagoDelAlta.ClaveEntrax]       = "true",
            [InterruptoresDePagoDelAlta.ClavePaisesEntrax] = "KZ,BY"
        });

        encendido.EntraxEnElPais("kz").Should().BeTrue();
        encendido.EntraxEnElPais(" BY ").Should().BeTrue();
        encendido.EntraxEnElPais("RU").Should().BeFalse();
        encendido.EntraxEnElPais(null).Should().BeFalse();
        (encendido with { Entrax = false }).EntraxEnElPais("KZ").Should().BeFalse();
    }

    // ── El lector de SignupAPI ────────────────────────────────────────────────

    private static async Task<AppDbContext> ConParametrosAsync(params (string Clave, string Valor)[] filas)
    {
        var db = InMemoryDbHelper.Create();
        foreach (var (clave, valor) in filas)
            db.GlobalParameters.Add(new GlobalParameter { Key = clave, Value = valor, CreatedBy = "prueba", CreationDate = Ahora });
        db.GlobalParameters.Add(new GlobalParameter { Key = "Otra.Cosa", Value = "true", CreatedBy = "prueba", CreationDate = Ahora });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Lee_los_tres_valores_de_GlobalParameters_y_llena_la_cache()
    {
        await using var db = await ConParametrosAsync(
            (InterruptoresDePagoDelAlta.ClaveTarjeta, "true"),
            (InterruptoresDePagoDelAlta.ClaveEntrax, "true"),
            (InterruptoresDePagoDelAlta.ClavePaisesEntrax, "kz"));
        var cache = new Mock<ICacheService>();
        Dictionary<string, string?>? guardado = null;
        cache.Setup(c => c.SetAsync(CacheKeys.SignupPaymentSwitches, It.IsAny<Dictionary<string, string?>>(),
                CacheKeys.SignupPaymentSwitchesTtl, It.IsAny<CancellationToken>()))
             .Callback((string _, Dictionary<string, string?> v, TimeSpan _, CancellationToken _) => guardado = v)
             .Returns(Task.CompletedTask);

        var i = await new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance, cache.Object).LeerAsync();

        i.Tarjeta.Should().BeTrue();
        i.Entrax.Should().BeTrue();
        i.PaisesEntrax.Should().Equal("KZ");
        guardado.Should().NotBeNull();
        guardado!.Keys.Should().BeEquivalentTo(InterruptoresDePagoDelAlta.Claves, "solo las tres claves del alta");
    }

    [Fact]
    public async Task Si_esta_en_la_cache_no_va_a_la_base()
    {
        await using var db = await ConParametrosAsync((InterruptoresDePagoDelAlta.ClaveTarjeta, "false"));
        var cache = new Mock<ICacheService>();
        cache.Setup(c => c.GetAsync<Dictionary<string, string?>>(CacheKeys.SignupPaymentSwitches, It.IsAny<CancellationToken>()))
             .ReturnsAsync(new Dictionary<string, string?> { [InterruptoresDePagoDelAlta.ClaveTarjeta] = "true" });

        var i = await new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance, cache.Object).LeerAsync();

        i.Tarjeta.Should().BeTrue("manda la caché mientras dura (1 min o hasta que el admin la borra)");
        cache.Verify(c => c.SetAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string?>>(), It.IsAny<TimeSpan>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Sin_cache_lee_la_base_cada_vez()
    {
        await using var db = await ConParametrosAsync((InterruptoresDePagoDelAlta.ClaveEntrax, "true"));
        var lector = new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance);

        (await lector.LeerAsync()).Entrax.Should().BeTrue();

        var fila = await db.GlobalParameters.SingleAsync(p => p.Key == InterruptoresDePagoDelAlta.ClaveEntrax);
        fila.Value = "false";
        await db.SaveChangesAsync();

        (await lector.LeerAsync()).Entrax.Should().BeFalse();
    }

    [Fact]
    public async Task Si_la_base_no_responde_falla_cerrado()
    {
        var db = InMemoryDbHelper.Create();
        await db.DisposeAsync();   // cualquier consulta lanza ObjectDisposedException

        var i = await new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance).LeerAsync();

        i.Should().BeEquivalentTo(InterruptoresDePagoDelAlta.Apagados);
    }

    [Fact]
    public async Task Si_la_cache_falla_tambien_falla_cerrado()
    {
        await using var db = await ConParametrosAsync((InterruptoresDePagoDelAlta.ClaveTarjeta, "true"));
        var cache = new Mock<ICacheService>();
        cache.Setup(c => c.GetAsync<Dictionary<string, string?>>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .ThrowsAsync(new InvalidOperationException("redis caido"));

        var i = await new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance, cache.Object).LeerAsync();

        i.Tarjeta.Should().BeFalse();
    }

    [Fact]
    public async Task Cancelar_no_se_disfraza_de_apagado()
    {
        await using var db = await ConParametrosAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => new LectorDePagosDelAlta(db, NullLogger<LectorDePagosDelAlta>.Instance).LeerAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── La migración siembra los valores de antes ─────────────────────────────

    [Fact]
    public void La_migracion_siembra_tarjeta_y_Entrax_apagados_y_Entrax_solo_en_Rusia()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        var archivo = Directory.GetFiles(Path.Combine(dir!.FullName, "MLMConquerorGlobalEdition.Repository", "Migrations"),
            "*_PagosDelAltaEnElAdmin.cs").Should().ContainSingle().Subject;
        var codigo = File.ReadAllText(archivo);

        codigo.Should().Contain("(\"Signup.CardEnabled\", \"false\"")
              .And.Contain("(\"Signup.EntraxEnabled\", \"false\"")
              .And.Contain("(\"Signup.EntraxCountries\", \"RU\"")
              .And.Contain("IF NOT EXISTS", "un entorno que ya tenga la fila no se pisa");
        InterruptoresDePagoDelAlta.Claves.Should().BeEquivalentTo("Signup.CardEnabled", "Signup.EntraxEnabled", "Signup.EntraxCountries");
    }
}
