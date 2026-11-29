using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Controllers;

/// <summary>
/// Relleno manual del Fast Start desde el admin (POST .../fast-start-bonus/backfill): con force=true cancela la
/// primera mitad Y sus partes retenidas antes de recalcular, sin duplicar la segunda mitad; y sigue la misma
/// regla que el alta y el barrido (si la ventana 1 se gano en la extendida, la 2 no se paga).
/// El controlador usa la hora real de Nueva York, asi que las fechas van relativas a ella.
/// </summary>
public class BackfillFastStartTests
{
    private static readonly DateTime Ahora = HoraNuevaYork.Ahora;

    private static AdminMemberCommissionsController Controlador(AppDbContext db) => new(db, Mock.Of<ICommissionsService>())
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };

    private static MemberProfile Miembro(string id, string? sponsor, DateTime alta, Guid? userId = null) => new()
    {
        MemberId = id, UserId = userId ?? Guid.NewGuid(), FirstName = id, LastName = "X",
        MemberType = MemberType.Ambassador, EnrollDate = alta, Country = "US", SponsorMemberId = sponsor, CreatedBy = "t",
    };

    private static async Task<AppDbContext> EscenarioAsync(DateTime finNormal)
    {
        var db = InMemoryDbHelper.Create();
        var userId = Guid.NewGuid();
        var sponsor = Miembro("SPON", null, Ahora.AddDays(-5), userId);
        db.MemberProfiles.Add(sponsor);
        db.CommissionCountDowns.Add(new MemberCommissionCountDown
        {
            MemberId = userId, Member = sponsor,
            FastStartBonus1Start = Ahora.AddDays(-5), FastStartBonus1End = finNormal,
            FastStartBonus1ExtendedStart = Ahora.AddDays(-5), FastStartBonus1ExtendedEnd = Ahora.AddDays(9),
            FastStartBonus2Start = Ahora.AddDays(-2), FastStartBonus2End = Ahora.AddDays(5),
            FastStartBonus3Start = Ahora.AddDays(9), FastStartBonus3End = Ahora.AddDays(16),
            CreatedBy = "t",
        });
        foreach (var (id, v) in new[] { (4, 1), (5, 2), (6, 3) })
            db.CommissionTypes.Add(new CommissionType
            {
                Id = id, Name = $"FSB W{v}", CommissionCategoryId = 2, IsActive = true, IsPaidOnSignup = true,
                TriggerOrder = v, Amount = 150m, PaymentDelayDays = 4, CreatedBy = "t",
            });
        await db.SaveChangesAsync();
        return db;
    }

    private static void Recluta(AppDbContext db, string id, DateTime alta)
    {
        db.MemberProfiles.Add(Miembro(id, "SPON", alta));
        db.MembershipSubscriptions.Add(new MembershipSubscription
        {
            MemberId = id, MembershipLevelId = 3, SubscriptionStatus = MembershipStatus.Active,
            ChangeReason = SubscriptionChangeReason.New, StartDate = alta, CreatedBy = "t",
        });
    }

    [Fact]
    public async Task Con_force_cancela_la_mitad_pagada_y_sus_retenidas_y_no_duplica_la_segunda_mitad()
    {
        await using var db = await EscenarioAsync(finNormal: Ahora.AddDays(2));
        Recluta(db, "R1", Ahora.AddDays(-4));
        Recluta(db, "R2", Ahora.AddDays(-3));
        // Calculo anterior equivocado: primera mitad y dos partes retenidas.
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = "SPON", SourceMemberId = "R2", SourceOrderId = "o-viejo", CommissionTypeId = 4,
            Amount = 150m, Status = CommissionEarningStatus.Pending, EarnedDate = Ahora.AddDays(-3), PaymentDate = Ahora, CreatedBy = "t",
        });
        db.CommissionEarnings.AddRange(RebillHolds.Hold("SPON", 4, 75m,
            [("R1", Ahora.AddDays(-4)), ("R2", Ahora.AddDays(-3))], Ahora.AddDays(-3), Ahora.AddDays(-3).Date, "t", "o-viejo"));
        await db.SaveChangesAsync();

        await Controlador(db).BackfillFastStartBonus("SPON", force: true, window: 1);

        var vivas = db.CommissionEarnings.Where(e => e.CommissionTypeId == 4 && e.Status != CommissionEarningStatus.Cancelled).ToList();
        vivas.Should().ContainSingle(e => e.Status == CommissionEarningStatus.Pending).Which.Amount.Should().Be(75m);
        vivas.Where(e => e.Status == CommissionEarningStatus.OnHold).Should().HaveCount(2);
        vivas.Where(e => e.Status == CommissionEarningStatus.OnHold).Sum(e => e.Amount).Should().Be(75m);
        db.CommissionEarnings.Count(e => e.CommissionTypeId == 4 && e.Status == CommissionEarningStatus.Cancelled).Should().Be(3);
    }

    [Fact]
    public async Task No_paga_la_ventana_2_si_la_1_se_gano_en_la_extendida()
    {
        // Fin de la normal hace 3 dias; la ventana 1 se gano hace 2 (en la extendida).
        await using var db = await EscenarioAsync(finNormal: Ahora.AddDays(-3));
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = "SPON", SourceMemberId = "OLD", SourceOrderId = "o-w1", CommissionTypeId = 4,
            Amount = 75m, Status = CommissionEarningStatus.Pending, EarnedDate = Ahora.AddDays(-2), PaymentDate = Ahora, CreatedBy = "t",
        });
        Recluta(db, "R3", Ahora.AddDays(-1));
        Recluta(db, "R4", Ahora.AddHours(-5));
        await db.SaveChangesAsync();

        await Controlador(db).BackfillFastStartBonus("SPON", force: false, window: 2);

        db.CommissionEarnings.Where(e => e.CommissionTypeId == 5).Should().BeEmpty();
    }
}
