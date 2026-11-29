using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SignupAPI.Jobs;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Jobs;

/// <summary>
/// Barrido de Fast Start cada 5 minutos: paga la ventana abierta cuando el patrocinador junta dos
/// Elite/Turbo inscritos en ella, una sola vez, y retiene la otra mitad hasta la recompra.
/// </summary>
public class FastStartBonusSweepJobTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27, 12, 0, 0);

    private sealed class Reloj : MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider
    {
        public DateTime Now => Ahora;
        public DateTime UtcNow => Ahora;
    }

    private static FastStartBonusSweepJob Barrido(AppDbContext db) =>
        new(db, new Reloj(), NullLogger<FastStartBonusSweepJob>.Instance);

    private static MemberProfile Miembro(string id, string? sponsor, DateTime enroll, Guid? userId = null) => new()
    {
        MemberId = id, UserId = userId ?? Guid.NewGuid(), FirstName = id, LastName = "X",
        MemberType = MemberType.Ambassador, EnrollDate = enroll, Country = "US",
        SponsorMemberId = sponsor, CreatedBy = "t",
    };

    private static void Suscripcion(AppDbContext db, string memberId, int nivel = 3) =>
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = memberId, MembershipLevelId = nivel, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = Ahora.AddDays(-2), CreatedBy = "t",
        });

    private static CommissionType Tipo(int id, int trigger) => new()
    {
        Id = id, Name = $"FSB-W{trigger}", IsActive = true, IsPaidOnSignup = true, IsSponsorBonus = false,
        TriggerOrder = trigger, Amount = 300m, PaymentDelayDays = 0, CreatedBy = "t",
    };

    /// <summary>
    /// Patrocinador con la ventana 1 abierta (de hace 3 dias a dentro de 11) y las demas en el futuro.
    /// </summary>
    private static async Task<(AppDbContext db, MemberCommissionCountDown cd)> EscenarioAsync(
        Action<MemberCommissionCountDown>? ajustar = null)
    {
        var db = InMemoryDbHelper.Create();
        var sponsorUser = Guid.NewGuid();
        var sponsor = Miembro("SPON", null, Ahora.AddDays(-3), sponsorUser);
        db.MemberProfiles.Add(sponsor);
        db.CommissionTypes.AddRange(Tipo(50, 1), Tipo(51, 2), Tipo(52, 3));
        var cd = new MemberCommissionCountDown
        {
            MemberId = sponsorUser, Member = sponsor,
            FastStartBonus1Start = Ahora.AddDays(-3), FastStartBonus1End = Ahora.AddDays(11),
            FastStartBonus1ExtendedStart = Ahora.AddDays(-3), FastStartBonus1ExtendedEnd = Ahora.AddDays(11),
            FastStartBonus2Start = Ahora.AddDays(12), FastStartBonus2End = Ahora.AddDays(19),
            FastStartBonus3Start = Ahora.AddDays(20), FastStartBonus3End = Ahora.AddDays(27),
            CreatedBy = "t",
        };
        ajustar?.Invoke(cd);
        db.CommissionCountDowns.Add(cd);
        await db.SaveChangesAsync();
        return (db, cd);
    }

    private static void Reclutas(AppDbContext db, params (string Id, DateTime Enroll)[] reclutas)
    {
        foreach (var (id, enroll) in reclutas)
        {
            db.MemberProfiles.Add(Miembro(id, "SPON", enroll));
            Suscripcion(db, id);
        }
    }

    [Fact]
    public async Task Con_dos_Elite_en_la_ventana_1_paga_la_mitad_retiene_la_otra_y_abre_la_ventana_2()
    {
        var (db, cd) = await EscenarioAsync();
        await using var _ = db;
        Reclutas(db, ("R1", Ahora.AddDays(-2)), ("R2", Ahora.AddDays(-1)));
        db.Orders.Add(new Orders
        {
            Id = "ord-r2", MemberId = "R2", OrderNo = "O-2", TotalAmount = 99m, Status = OrderStatus.Completed,
            OrderDate = Ahora.AddDays(-1), CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        var pagada = db.CommissionEarnings.Single(e => e.Status == CommissionEarningStatus.Pending);
        pagada.BeneficiaryMemberId.Should().Be("SPON");
        pagada.CommissionTypeId.Should().Be(50);
        pagada.Amount.Should().Be(150m);
        pagada.SourceMemberId.Should().Be("R2");
        pagada.SourceOrderId.Should().Be("ord-r2");
        var retenidas = db.CommissionEarnings.Where(e => e.Status == CommissionEarningStatus.OnHold).ToList();
        retenidas.Should().HaveCount(2);
        retenidas.Sum(e => e.Amount).Should().Be(150m);

        // La ventana 2 se abre desde que se califico (cuando R2 entro, ayer), no desde la corrida del barrido.
        pagada.EarnedDate.Should().Be(Ahora.AddDays(-1));
        var guardado = db.CommissionCountDowns.Single();
        guardado.FastStartBonus2Start.Should().Be(Ahora.AddDays(-1));
        guardado.FastStartBonus2End.Should().Be(Ahora.AddDays(6));
    }

    [Fact]
    public async Task Una_segunda_corrida_no_vuelve_a_pagar()
    {
        var (db, _) = await EscenarioAsync();
        await using var __ = db;
        Reclutas(db, ("R1", Ahora.AddDays(-2)), ("R2", Ahora.AddDays(-1)));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();
        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Count(e => e.Status == CommissionEarningStatus.Pending).Should().Be(1);
    }

    [Fact]
    public async Task Un_solo_recluta_con_dos_suscripciones_activas_no_cuenta_como_dos()
    {
        var (db, _) = await EscenarioAsync();
        await using var __ = db;
        Reclutas(db, ("R1", Ahora.AddDays(-2)));
        Suscripcion(db, "R1", nivel: 4);
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Reclutas_VIP_o_fuera_de_la_ventana_no_cuentan()
    {
        var (db, _) = await EscenarioAsync();
        await using var __ = db;
        Reclutas(db, ("R1", Ahora.AddDays(-2)), ("ANTES", Ahora.AddDays(-5)));
        db.MemberProfiles.Add(Miembro("VIP", "SPON", Ahora.AddDays(-1)));
        Suscripcion(db, "VIP", nivel: 2);
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Sin_fechas_de_la_ventana_3_las_deriva_del_FSB2_ganado_y_la_paga()
    {
        // Ventanas 1 y 2 ya cerradas; FSB2 ganado hace 2 dias pero la ventana 3 nunca se escribio.
        var (db, _) = await EscenarioAsync(cd =>
        {
            cd.FastStartBonus1Start = Ahora.AddDays(-30); cd.FastStartBonus1End = Ahora.AddDays(-20);
            cd.FastStartBonus1ExtendedStart = Ahora.AddDays(-30); cd.FastStartBonus1ExtendedEnd = Ahora.AddDays(-20);
            cd.FastStartBonus2Start = Ahora.AddDays(-9); cd.FastStartBonus2End = Ahora.AddDays(-2);
            cd.FastStartBonus3Start = default; cd.FastStartBonus3End = default;
        });
        await using var __ = db;
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = "SPON", SourceMemberId = "OLD", SourceOrderId = "o-old", CommissionTypeId = 51,
            Amount = 150m, Status = CommissionEarningStatus.Paid, EarnedDate = Ahora.AddDays(-2),
            PaymentDate = Ahora.AddDays(-2), CreatedBy = "t",
        });
        Reclutas(db, ("R1", Ahora.AddDays(-1)), ("R2", Ahora.AddHours(-3)));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        var cd = db.CommissionCountDowns.Single();
        cd.FastStartBonus3Start.Should().Be(Ahora.AddDays(-2));
        cd.FastStartBonus3End.Should().Be(Ahora.AddDays(5));
        db.CommissionEarnings.Should().ContainSingle(e => e.CommissionTypeId == 52 && e.Status == CommissionEarningStatus.Pending);
    }

    [Fact]
    public async Task Sin_ventana_abierta_no_paga_aunque_haya_reclutas()
    {
        var (db, _) = await EscenarioAsync(cd =>
        {
            cd.FastStartBonus1Start = Ahora.AddDays(-30); cd.FastStartBonus1End = Ahora.AddDays(-20);
            cd.FastStartBonus1ExtendedStart = Ahora.AddDays(-30); cd.FastStartBonus1ExtendedEnd = Ahora.AddDays(-20);
        });
        await using var __ = db;
        Reclutas(db, ("R1", Ahora.AddDays(-25)), ("R2", Ahora.AddDays(-24)));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Should().BeEmpty();
    }
}
