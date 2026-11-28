using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Plan p. 4 y 8: la segunda mitad del Fast Start Bonus y del Boost Bonus se paga con la recompra del mes
/// siguiente, con 14 dias de gracia. Cada parte espera la recompra de su miembro.
/// </summary>
public class RebillHoldResolverTests
{
    private static readonly DateTime Alta = new(2026, 11, 2, 10, 0, 0);
    private static readonly DateTime Calificacion = new(2026, 11, 5, 10, 0, 0);
    private static DateTime Limite => Alta.Date.AddMonths(1).AddDays(15).AddSeconds(-1); // 16-dic a las 23:59:59

    private const int FsbTypeId = 4;
    private const int BoostTypeId = 26;

    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.CommissionTypes.AddRange(
            new CommissionType { Id = FsbTypeId, Name = "FSB W1", CommissionCategoryId = 2, IsActive = true, Amount = 150m, PaymentDelayDays = 0, CreatedBy = "t" },
            new CommissionType { Id = BoostTypeId, Name = "Boost Gold", CommissionCategoryId = 4, IsActive = true, Amount = 600m, CreatedBy = "t" });
        db.CommissionEarnings.AddRange(RebillHolds.Hold("SPONSOR", FsbTypeId, 75m,
            [("M1", Alta), ("M2", Alta)], Calificacion, Calificacion.Date, "t", "o-M2"));
        db.CommissionEarnings.AddRange(RebillHolds.Hold("GOLD", BoostTypeId, 300m,
            [("M1", Alta)], Calificacion, Calificacion.Date, "t"));
        await db.SaveChangesAsync();
        return db;
    }

    private static void Renovacion(AppDbContext db, string miembro, DateTime fecha, bool deMembresia = true) =>
        db.Orders.Add(new Orders
        {
            Id = $"r-{miembro}-{fecha:MMdd}", MemberId = miembro, TotalAmount = 99m, Status = OrderStatus.Completed,
            OrderDate = fecha, MembershipSubscriptionId = deMembresia ? $"sub-{miembro}" : null, CreatedBy = "t",
        });

    [Fact]
    public void El_reparto_suma_exacto()
    {
        RebillHolds.Split(100m, 3).Should().Equal(33.33m, 33.33m, 33.34m);
        RebillHolds.Split(75m, 2).Should().Equal(37.5m, 37.5m);
    }

    [Fact]
    public async Task La_recompra_dentro_de_la_gracia_libera_solo_la_parte_de_ese_miembro()
    {
        await using var db = await EscenarioAsync();
        var recompra = Alta.AddMonths(1).AddDays(3);
        Renovacion(db, "M1", recompra);
        await db.SaveChangesAsync();

        var r = await new RebillHoldResolver(db).ResolveAsync(recompra.AddHours(1));

        r.Released.Should().Be(2); // su parte del FSB y su parte del Boost
        r.ReleasedAmount.Should().Be(37.5m + 300m);
        r.StillWaiting.Should().Be(1); // la parte de M2 sigue esperando

        var fsbM1 = db.CommissionEarnings.Single(e => e.CommissionTypeId == FsbTypeId && e.SourceMemberId == "M1");
        fsbM1.Status.Should().Be(CommissionEarningStatus.Pending);
        fsbM1.PaymentDate.Should().Be(recompra); // FSB: sin demora desde la recompra
        var boost = db.CommissionEarnings.Single(e => e.CommissionTypeId == BoostTypeId);
        boost.PaymentDate.Should().Be(CommissionPaymentDates.Boost(recompra)); // del 1 al 15: el 30
        db.CommissionEarnings.Single(e => e.SourceMemberId == "M2").Status.Should().Be(CommissionEarningStatus.OnHold);
    }

    [Fact]
    public async Task Sin_recompra_al_pasar_la_gracia_se_pierde()
    {
        await using var db = await EscenarioAsync();

        var antes = await new RebillHoldResolver(db).ResolveAsync(Limite.AddHours(-1));
        antes.Expired.Should().Be(0);
        antes.StillWaiting.Should().Be(3);

        var despues = await new RebillHoldResolver(db).ResolveAsync(Limite.AddHours(1));
        despues.Expired.Should().Be(3);
        despues.ExpiredAmount.Should().Be(375m);
        db.CommissionEarnings.Should().AllSatisfy(e => e.Status.Should().Be(CommissionEarningStatus.Cancelled));
    }

    [Fact]
    public async Task Una_recompra_despues_de_la_fecha_limite_no_libera()
    {
        await using var db = await EscenarioAsync();
        Renovacion(db, "M1", Limite.AddDays(2));
        await db.SaveChangesAsync();

        var r = await new RebillHoldResolver(db).ResolveAsync(Limite.AddDays(3));

        r.Released.Should().Be(0);
        r.Expired.Should().Be(3);
    }

    [Fact]
    public async Task El_pedido_del_alta_o_uno_sin_membresia_no_cuenta_como_recompra()
    {
        await using var db = await EscenarioAsync();
        Renovacion(db, "M1", Alta);                                      // antes de la retencion
        Renovacion(db, "M2", Alta.AddMonths(1), deMembresia: false);    // compra suelta, no renovacion
        await db.SaveChangesAsync();

        var r = await new RebillHoldResolver(db).ResolveAsync(Alta.AddMonths(1).AddDays(1));

        r.Released.Should().Be(0);
        r.StillWaiting.Should().Be(3);
    }

    [Fact]
    public async Task Resolver_dos_veces_no_libera_dos_veces()
    {
        await using var db = await EscenarioAsync();
        Renovacion(db, "M2", Alta.AddMonths(1));
        await db.SaveChangesAsync();

        var primera = await new RebillHoldResolver(db).ResolveAsync(Alta.AddMonths(1).AddDays(1), "M2");
        var segunda = await new RebillHoldResolver(db).ResolveAsync(Alta.AddMonths(1).AddDays(1), "M2");

        primera.Released.Should().Be(1);
        segunda.Released.Should().Be(0);
    }

    [Fact]
    public void El_pago_del_Boost_en_febrero_es_el_ultimo_dia()
    {
        CommissionPaymentDates.Boost(new DateTime(2027, 2, 10)).Should().Be(new DateTime(2027, 2, 28));
        CommissionPaymentDates.Boost(new DateTime(2026, 11, 20)).Should().Be(new DateTime(2026, 12, 15));
    }
}
