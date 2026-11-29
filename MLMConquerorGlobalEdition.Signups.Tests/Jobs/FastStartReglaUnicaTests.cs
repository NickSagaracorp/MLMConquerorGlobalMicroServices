using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SignupAPI.Jobs;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Jobs;

/// <summary>
/// Fast Start con una sola regla en el alta y en el barrido:
/// - Decision de Nick: si la ventana 1 se gana en su parte EXTENDIDA (despues del fin de la ventana normal),
///   las ventanas 2 y 3 se pierden: no se abren ni se pagan. Es la misma regla con la que la pantalla las oculta.
/// - El recluta "activo" se mide en el momento de calificar (MembershipStatusHistories, como el Car), no hoy:
///   quien estaba activo cuando el patrocinador junto a los dos y cancelo despues sigue contando.
/// </summary>
public class FastStartReglaUnicaTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27, 12, 0, 0);

    private sealed class Reloj : MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider
    {
        public DateTime Now => Ahora;
        public DateTime UtcNow => Ahora;
    }

    private static FastStartBonusSweepJob Barrido(AppDbContext db) =>
        new(db, new Reloj(), NullLogger<FastStartBonusSweepJob>.Instance);

    private static MemberProfile Miembro(string id, string? sponsor, DateTime alta, Guid? userId = null) => new()
    {
        MemberId = id, UserId = userId ?? Guid.NewGuid(), FirstName = id, LastName = "X",
        MemberType = MemberType.Ambassador, EnrollDate = alta, Country = "US", SponsorMemberId = sponsor, CreatedBy = "t",
    };

    private static CommissionType Tipo(int id, int ventana) => new()
    {
        Id = id, Name = $"FSB-W{ventana}", CommissionCategoryId = 2, IsActive = true, IsPaidOnSignup = true,
        TriggerOrder = ventana, Amount = 300m, PaymentDelayDays = 0, CreatedBy = "t",
    };

    /// <summary>
    /// Ventana 1 normal de hace 10 dias a hace 3; la extendida hasta dentro de 4. La 2 por defecto, de hace 3 dias a
    /// dentro de 4.
    /// </summary>
    private static async Task<AppDbContext> EscenarioAsync(Action<MemberCommissionCountDown>? ajustar = null)
    {
        var db = InMemoryDbHelper.Create();
        var userId = Guid.NewGuid();
        var sponsor = Miembro("SPON", null, Ahora.AddDays(-10), userId);
        db.MemberProfiles.Add(sponsor);
        db.CommissionTypes.AddRange(Tipo(50, 1), Tipo(51, 2), Tipo(52, 3));
        var cd = new MemberCommissionCountDown
        {
            MemberId = userId, Member = sponsor,
            FastStartBonus1Start = Ahora.AddDays(-10), FastStartBonus1End = Ahora.AddDays(-3),
            FastStartBonus1ExtendedStart = Ahora.AddDays(-10), FastStartBonus1ExtendedEnd = Ahora.AddDays(4),
            FastStartBonus2Start = Ahora.AddDays(-3), FastStartBonus2End = Ahora.AddDays(4),
            FastStartBonus3Start = Ahora.AddDays(4), FastStartBonus3End = Ahora.AddDays(11),
            CreatedBy = "t",
        };
        ajustar?.Invoke(cd);
        db.CommissionCountDowns.Add(cd);
        await db.SaveChangesAsync();
        return db;
    }

    private static MembershipSubscription Recluta(AppDbContext db, string id, DateTime alta,
        MembershipStatus estado = MembershipStatus.Active)
    {
        db.MemberProfiles.Add(Miembro(id, "SPON", alta));
        var s = new MembershipSubscription
        {
            Id = $"sub-{id}", MemberId = id, MembershipLevelId = 3, SubscriptionStatus = estado,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, CreatedBy = "t",
        };
        db.MembershipSubscriptions.Add(s);
        return s;
    }

    private static void Cancelada(AppDbContext db, string id, DateTime cuando) =>
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = id, SubscriptionId = $"sub-{id}", MembershipLevelId = 3,
            OldStatus = MembershipStatus.Active, NewStatus = MembershipStatus.Cancelled, ChangedAt = cuando, CreatedBy = "t",
        });

    private static void Ganada(AppDbContext db, int tipo, DateTime cuando) =>
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = "SPON", SourceMemberId = "OLD", SourceOrderId = $"o-old-{tipo}", CommissionTypeId = tipo,
            Amount = 150m, Status = CommissionEarningStatus.Pending, EarnedDate = cuando, PaymentDate = cuando, CreatedBy = "t",
        });

    [Fact]
    public async Task Si_la_ventana_1_se_gana_en_la_extendida_el_barrido_no_abre_la_ventana_2()
    {
        await using var db = await EscenarioAsync();
        Recluta(db, "R1", Ahora.AddDays(-2));
        Recluta(db, "R2", Ahora.AddDays(-1));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Should().ContainSingle(e => e.CommissionTypeId == 50 && e.Status == CommissionEarningStatus.Pending);
        var cd = db.CommissionCountDowns.Single();
        cd.FastStartBonus2Start.Should().Be(Ahora.AddDays(-3), "la ventana 2 no se abre: se perdio");
        cd.FastStartBonus2End.Should().Be(Ahora.AddDays(4));
    }

    [Fact]
    public async Task Si_la_ventana_1_se_gano_en_la_extendida_el_barrido_no_paga_la_ventana_2()
    {
        // La ventana 1 se gano hace 2 dias (despues del fin de la normal) y un binario viejo abrio la 2.
        await using var db = await EscenarioAsync(cd => { cd.FastStartBonus2Start = Ahora.AddDays(-2); cd.FastStartBonus2End = Ahora.AddDays(5); });
        Ganada(db, 50, Ahora.AddDays(-2));
        Recluta(db, "R3", Ahora.AddDays(-1));
        Recluta(db, "R4", Ahora.AddHours(-6));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Where(e => e.CommissionTypeId == 51).Should().BeEmpty();
    }

    [Fact]
    public async Task Si_la_ventana_1_se_gano_en_la_extendida_el_alta_no_paga_la_ventana_2()
    {
        await using var db = await EscenarioAsync(cd => { cd.FastStartBonus2Start = Ahora.AddDays(-2); cd.FastStartBonus2End = Ahora.AddDays(5); });
        Ganada(db, 50, Ahora.AddDays(-2));
        Recluta(db, "R3", Ahora.AddDays(-1));
        db.MemberProfiles.Add(Miembro("NEW", "SPON", Ahora));
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Elite", Description = "", ImageUrl = "", MonthlyFee = 99, SetupFee = 0,
            MembershipLevelId = 3, IsActive = true, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = "ORD-NEW", ProductId = "ELITE", Quantity = 1, UnitPrice = 99, CreatedBy = "t" });
        await db.SaveChangesAsync();

        await new FastStartBonusService(db).ComputeAsync("SPON", "NEW", "ORD-NEW", Ahora, "t", CancellationToken.None);
        await db.SaveChangesAsync();

        db.CommissionEarnings.Where(e => e.CommissionTypeId == 51).Should().BeEmpty();
    }

    [Fact]
    public async Task Si_la_ventana_1_se_gana_en_la_normal_la_2_si_se_abre_desde_ese_momento()
    {
        await using var db = await EscenarioAsync(cd =>
        {
            cd.FastStartBonus1End = Ahora.AddDays(1);
            cd.FastStartBonus2Start = Ahora.AddDays(1); cd.FastStartBonus2End = Ahora.AddDays(8);
        });
        Recluta(db, "R1", Ahora.AddDays(-2));
        Recluta(db, "R2", Ahora.AddDays(-1));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        var cd = db.CommissionCountDowns.Single();
        cd.FastStartBonus2Start.Should().Be(Ahora.AddDays(-1), "se gano cuando R2 quedo activo");
        cd.FastStartBonus2End.Should().Be(Ahora.AddDays(6));
    }

    [Fact]
    public async Task Un_recluta_activo_al_calificar_que_cancelo_despues_sigue_contando()
    {
        await using var db = await EscenarioAsync(cd => cd.FastStartBonus1End = Ahora.AddDays(1));
        Recluta(db, "R1", Ahora.AddDays(-2), MembershipStatus.Cancelled);
        Cancelada(db, "R1", Ahora.AddHours(-2));      // cancelo hoy, despues de que R2 entro ayer
        Recluta(db, "R2", Ahora.AddDays(-1));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        var pagada = db.CommissionEarnings.Single(e => e.Status == CommissionEarningStatus.Pending);
        pagada.CommissionTypeId.Should().Be(50);
        pagada.EarnedDate.Should().Be(Ahora.AddDays(-1));
    }

    [Fact]
    public async Task Un_recluta_que_cancelo_antes_de_que_entrara_el_segundo_no_cuenta()
    {
        await using var db = await EscenarioAsync(cd => cd.FastStartBonus1End = Ahora.AddDays(1));
        Recluta(db, "R1", Ahora.AddDays(-2), MembershipStatus.Cancelled);
        Cancelada(db, "R1", Ahora.AddDays(-1.5));
        Recluta(db, "R2", Ahora.AddDays(-1));
        await db.SaveChangesAsync();

        await Barrido(db).ExecuteAsync();

        db.CommissionEarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(-4, false)]   // ganada dentro de la normal
    [InlineData(-2, true)]    // ganada en la extendida
    public void La_pantalla_y_el_motor_comparten_la_regla_de_la_extendida(int diasGanada, bool perdidas)
    {
        var finNormal = Ahora.AddDays(-3);
        var finExtendida = Ahora.AddDays(4);

        FastStartReglas.Ventana1GanadaEnExtendida(finNormal, finExtendida, Ahora.AddDays(diasGanada))
            .Should().Be(perdidas);
    }
}
