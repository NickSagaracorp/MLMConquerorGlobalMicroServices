using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Billing.Services.Routing;
using MLMConquerorGlobalEdition.Billing.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Billing;
using MLMConquerorGlobalEdition.Domain.Entities.General;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Billing;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.Billing.Tests.Services;

/// <summary>
/// Decisión de Nick (30-nov-2026): el gateway de cada cobro con tarjeta lo elige Spreedly con sus Workflows, salvo
/// que el admin encienda el motor propio (GlobalParameters Billing.CardRouting = Rules). Con Spreedly el plan es un
/// paso SpreedlyWorkflow en USD sin fallback y no se tocan reglas, splits ni contadores; con Rules todo sigue igual;
/// el override del admin manda siempre; ausente o ilegible es Spreedly.
/// </summary>
public class RuteoPorSpreedlyTests
{
    private static readonly DateTime Ahora = new(2026, 11, 30, 20, 0, 0);

    private static IDateTimeProvider Reloj()
    {
        var m = new Mock<IDateTimeProvider>();
        m.Setup(c => c.Now).Returns(Ahora);
        return m.Object;
    }

    /// <summary>Conversión que no debería llamarse: si se llama, devuelve otro importe y la prueba lo ve.</summary>
    private static Mock<ICurrencyConversionService> Conversion()
    {
        var m = new Mock<ICurrencyConversionService>();
        m.Setup(c => c.ConvertAsync(It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<CancellationToken>()))
         .ReturnsAsync(Result<decimal>.Success(1m));
        return m;
    }

    private static ILectorDeRuteoDeTarjeta Lector(AppDbContext db, ICacheService? cache = null)
        => new LectorDeRuteoDeTarjeta(db, NullLogger<LectorDeRuteoDeTarjeta>.Instance, cache);

    private static GatewayRouter Router(AppDbContext db, ILectorDeRuteoDeTarjeta lector, ICurrencyConversionService? conv = null)
        => new(db, new GatewaySplitSelector(db, Reloj()), conv ?? Conversion().Object, lector);

    private static GatewayRoutingContext Ctx(decimal amount = 129.95m, CardProcessor? overrideP = null, string pais = "FR") => new()
    {
        OperationType        = BillingOperationType.Payment,
        CardBrand            = CardBrand.Visa,
        CardholderCountryIso = pais,
        AmountUsd            = amount,
        MemberId             = "m-1",
        AdminOverride        = overrideP
    };

    /// <summary>
    /// Regla catch-all a dos procesadores con CurrencyPolicy EUR y un fallback: todo lo que el modo Spreedly ignora.
    /// </summary>
    private static async Task<AppDbContext> ConReglasAsync(string? modo)
    {
        var db = TestDbContextFactory.Create();
        if (modo is not null)
            db.GlobalParameters.Add(new GlobalParameter { Key = RuteoDeTarjeta.Clave, Value = modo, CreatedBy = "prueba", CreationDate = Ahora });

        var eur = new CurrencyPolicy { PresentmentCurrency = "EUR", MarkupPercent = 2m, IsActive = true, CreatedBy = "prueba", CreationDate = Ahora };
        db.CurrencyPolicies.Add(eur);
        await db.SaveChangesAsync();

        db.GatewayRoutingRules.Add(new GatewayRoutingRule
        {
            OperationType = BillingOperationType.Payment, IsCatchAll = true, IsActive = true,
            CurrencyPolicyId = eur.Id, CurrencyPolicy = eur, CreatedBy = "prueba", CreationDate = Ahora,
            Splits = new List<GatewayRoutingRuleSplit>
            {
                new() { CardProcessor = CardProcessor.CheckoutEUR, WeightPercent = 60, SortOrder = 1, CreatedBy = "prueba", CreationDate = Ahora },
                new() { CardProcessor = CardProcessor.Shift4,      WeightPercent = 40, SortOrder = 2, CreatedBy = "prueba", CreationDate = Ahora }
            }
        });
        db.GatewayFallbackRules.Add(new GatewayFallbackRule
        {
            OperationType = BillingOperationType.Payment, PrimaryProcessor = CardProcessor.CheckoutEUR,
            StepOrder = 1, NextProcessor = CardProcessor.NmiSpreedly, ForceUsdOnFallback = true,
            CreatedBy = "prueba", CreationDate = Ahora
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static void EsElPlanDeSpreedly(GatewayRoutingPlan plan, decimal amount)
    {
        plan.RouteBucketKey.Should().Be("spreedly-workflow");
        plan.Steps.Should().ContainSingle("sin fallback: los reintentos son del Workflow de Spreedly");
        var paso = plan.Steps[0];
        paso.CardProcessor.Should().Be(CardProcessor.SpreedlyWorkflow);
        paso.PresentmentCurrency.Should().Be("USD");
        paso.Amount.Should().Be(amount);
        paso.FallbackStepIndex.Should().Be(0);
        paso.DelayMinutes.Should().Be(0);
    }

    // ── Modo Spreedly ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Con_Spreedly_un_solo_paso_en_USD_sin_fallback_y_sin_tocar_contadores_ni_conversion()
    {
        await using var db = await ConReglasAsync(RuteoDeTarjeta.ValorSpreedly);
        var conv = Conversion();

        var r = await Router(db, Lector(db), conv.Object).ResolveAsync(Ctx(129.95m));

        r.IsSuccess.Should().BeTrue();
        EsElPlanDeSpreedly(r.Value!, 129.95m);
        db.ChangeTracker.Entries<GatewayRoutingCounter>().Should().BeEmpty("el reparto lo hace Spreedly, no los splits");
        (await db.GatewayRoutingCounters.CountAsync()).Should().Be(0);
        conv.Verify(c => c.ConvertAsync(It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<CancellationToken>()),
            Times.Never, "la CurrencyPolicy es del motor propio");
    }

    [Fact]
    public async Task Con_Spreedly_no_hace_falta_ninguna_regla()
    {
        await using var db = TestDbContextFactory.Create();

        var r = await Router(db, Lector(db)).ResolveAsync(Ctx(50m, pais: "ZZ"));

        r.IsSuccess.Should().BeTrue("sin reglas el motor propio daría NO_ROUTING_RULE");
        EsElPlanDeSpreedly(r.Value!, 50m);
    }

    [Theory]
    [InlineData(null)]          // sin fila
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("spreedly")]
    [InlineData("Reglas")]      // ilegible
    [InlineData("true")]
    public async Task Ausente_o_ilegible_es_Spreedly(string? valor)
    {
        await using var db = await ConReglasAsync(valor);

        var r = await Router(db, Lector(db)).ResolveAsync(Ctx(10m));

        EsElPlanDeSpreedly(r.Value!, 10m);
    }

    [Fact]
    public async Task Si_la_base_no_responde_es_Spreedly()
    {
        var caida = TestDbContextFactory.Create();
        await caida.DisposeAsync();   // cualquier consulta lanza

        (await Lector(caida).LeerAsync()).Should().Be(ModoDeRuteoDeTarjeta.Spreedly);
    }

    // ── Modo Rules: el motor propio, como antes ───────────────────────────────

    [Theory]
    [InlineData("Rules")]
    [InlineData(" rules ")]
    public async Task Con_Rules_el_plan_es_el_del_motor_propio(string valor)
    {
        await using var db = await ConReglasAsync(valor);
        var conv = new Mock<ICurrencyConversionService>();
        conv.Setup(c => c.ConvertAsync(100m, "EUR", 2m, It.IsAny<CancellationToken>())).ReturnsAsync(Result<decimal>.Success(93m));

        var r = await Router(db, Lector(db), conv.Object).ResolveAsync(Ctx(100m));

        r.IsSuccess.Should().BeTrue();
        r.Value!.RouteBucketKey.Should().NotBe("spreedly-workflow");
        r.Value.Steps.Should().HaveCount(2);
        r.Value.Steps[0].CardProcessor.Should().Be(CardProcessor.CheckoutEUR, "primer split, contadores a cero");
        r.Value.Steps[0].PresentmentCurrency.Should().Be("EUR");
        r.Value.Steps[0].Amount.Should().Be(93m);
        r.Value.Steps[1].CardProcessor.Should().Be(CardProcessor.NmiSpreedly);
        r.Value.Steps[1].PresentmentCurrency.Should().Be("USD");
        // El selector apunta el contador en el contexto; lo guarda quien guarda el cobro.
        db.ChangeTracker.Entries<GatewayRoutingCounter>().Sum(e => e.Entity.AttemptCount)
            .Should().Be(1, "el split se apunta como siempre");
    }

    [Fact]
    public async Task Con_Rules_y_sin_regla_sigue_fallando_como_antes()
    {
        await using var db = TestDbContextFactory.Create();
        db.GlobalParameters.Add(new GlobalParameter { Key = RuteoDeTarjeta.Clave, Value = "Rules", CreatedBy = "prueba", CreationDate = Ahora });
        await db.SaveChangesAsync();

        var r = await Router(db, Lector(db)).ResolveAsync(Ctx());

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("NO_ROUTING_RULE");
    }

    // ── Override del admin ────────────────────────────────────────────────────

    [Theory]
    [InlineData(ModoDeRuteoDeTarjeta.Spreedly)]
    [InlineData(ModoDeRuteoDeTarjeta.Rules)]
    public async Task El_override_del_admin_manda_en_los_dos_modos(ModoDeRuteoDeTarjeta modo)
    {
        await using var db = TestDbContextFactory.Create();
        var lector = new Mock<ILectorDeRuteoDeTarjeta>();
        lector.Setup(l => l.LeerAsync(It.IsAny<CancellationToken>())).ReturnsAsync(modo);

        var r = await Router(db, lector.Object).ResolveAsync(Ctx(75m, CardProcessor.Shift4));

        r.Value!.RouteBucketKey.Should().Be("admin-override");
        r.Value.Steps.Should().ContainSingle().Which.CardProcessor.Should().Be(CardProcessor.Shift4);
        r.Value.Steps[0].Amount.Should().Be(75m);
        lector.Verify(l => l.LeerAsync(It.IsAny<CancellationToken>()), Times.Never, "el override ni siquiera mira el modo");
    }

    // ── Procesador por defecto (planificador y despacho) ──────────────────────

    [Fact]
    public void El_procesador_por_defecto_depende_del_modo()
    {
        GatewayRouter.ProcesadorPorDefecto(ModoDeRuteoDeTarjeta.Spreedly).Should().Be(CardProcessor.SpreedlyWorkflow);
        GatewayRouter.ProcesadorPorDefecto(ModoDeRuteoDeTarjeta.Rules).Should().Be(CardProcessor.NmiSpreedly);
        ((int)CardProcessor.SpreedlyWorkflow).Should().Be(8, "el enum se guarda como int: el valor no puede cambiar");
    }

    // ── El valor crudo ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Spreedly", true, ModoDeRuteoDeTarjeta.Spreedly)]
    [InlineData(" rules ", true, ModoDeRuteoDeTarjeta.Rules)]
    [InlineData("SPREEDLY", true, ModoDeRuteoDeTarjeta.Spreedly)]
    [InlineData("", false, ModoDeRuteoDeTarjeta.Spreedly)]
    [InlineData(null, false, ModoDeRuteoDeTarjeta.Spreedly)]
    [InlineData("MLM", false, ModoDeRuteoDeTarjeta.Spreedly)]
    public void TryParse_solo_acepta_Spreedly_o_Rules(string? valor, bool valido, ModoDeRuteoDeTarjeta modo)
    {
        RuteoDeTarjeta.TryParse(valor, out var leido).Should().Be(valido);
        leido.Should().Be(modo);
        RuteoDeTarjeta.Texto(ModoDeRuteoDeTarjeta.Rules).Should().Be("Rules");
        RuteoDeTarjeta.Texto(ModoDeRuteoDeTarjeta.Spreedly).Should().Be("Spreedly");
    }

    // ── El lector: caché corta ────────────────────────────────────────────────

    [Fact]
    public async Task El_lector_llena_la_cache_y_despues_manda_la_cache()
    {
        await using var db = await ConReglasAsync("Rules");
        var cache = new Mock<ICacheService>();
        string? guardado = null;
        cache.Setup(c => c.SetAsync(CacheKeys.BillingCardRouting, It.IsAny<string>(), CacheKeys.BillingCardRoutingTtl, It.IsAny<CancellationToken>()))
             .Callback((string _, string v, TimeSpan _, CancellationToken _) => guardado = v)
             .Returns(Task.CompletedTask);

        (await Lector(db, cache.Object).LeerAsync()).Should().Be(ModoDeRuteoDeTarjeta.Rules);
        guardado.Should().Be("Rules");

        cache.Setup(c => c.GetAsync<string>(CacheKeys.BillingCardRouting, It.IsAny<CancellationToken>())).ReturnsAsync("Spreedly");
        (await Lector(db, cache.Object).LeerAsync()).Should().Be(ModoDeRuteoDeTarjeta.Spreedly, "manda la caché mientras dura");
    }

    [Fact]
    public async Task Sin_fila_se_guarda_vacio_en_la_cache_para_no_volver_a_la_base()
    {
        await using var db = TestDbContextFactory.Create();
        var cache = new Mock<ICacheService>();

        (await Lector(db, cache.Object).LeerAsync()).Should().Be(ModoDeRuteoDeTarjeta.Spreedly);

        cache.Verify(c => c.SetAsync(CacheKeys.BillingCardRouting, string.Empty, CacheKeys.BillingCardRoutingTtl, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancelar_no_se_disfraza_de_Spreedly()
    {
        await using var db = TestDbContextFactory.Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => Lector(db).LeerAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── La migración siembra Spreedly ─────────────────────────────────────────

    [Fact]
    public void La_migracion_siembra_Spreedly_sin_pisar_un_valor_existente()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        var archivo = Directory.GetFiles(Path.Combine(dir!.FullName, "MLMConquerorGlobalEdition.Repository", "Migrations"),
            "*_RuteoDeTarjetaPorSpreedly.cs").Should().ContainSingle().Subject;
        var codigo = File.ReadAllText(archivo);

        codigo.Should().Contain($"private const string Clave = \"{RuteoDeTarjeta.Clave}\"")
              .And.Contain("VALUES (N'{Clave}', N'Spreedly'")
              .And.Contain("IF NOT EXISTS", "un entorno que ya tenga la fila no se pisa")
              .And.Contain("AT TIME ZONE 'Eastern Standard Time'", "fechas en hora de Nueva York");
        RuteoDeTarjeta.Clave.Should().Be("Billing.CardRouting");
    }
}
