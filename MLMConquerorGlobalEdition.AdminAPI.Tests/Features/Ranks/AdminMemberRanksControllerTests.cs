using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using MLMConquerorGlobalEdition.AdminAPI.Features.Ranks.SetLifetimeRank;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Constants;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;
using Xunit;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.Ranks;

/// <summary>
/// Override del rango de por vida (PUT …/ranks/lifetime): el de por vida y el vigente quedan en el rango indicado, el
/// Rank Achievement no paga lo fijado a mano ni reabre lo pagado, y queda auditado. Hora de Nueva York (IDateTimeProvider.Now).
/// </summary>
public class AdminMemberRanksControllerTests
{
    private static readonly DateTime Ahora = new(2026, 10, 21, 9, 30, 0);

    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        foreach (var (id, nombre, orden) in new[] { (1, "Silver", 1), (2, "Gold", 2), (5, "Jade", 5) })
            db.RankDefinitions.Add(new RankDefinition { Id = id, Name = nombre, SortOrder = orden, Status = RankDefinitionStatus.Active, CreationDate = Ahora, CreatedBy = "s" });
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = "AMB-1", Email = "amb-1@example.com", FirstName = "Ana", LastName = "Ruiz",
            MemberType = MemberType.Ambassador, Status = MemberAccountStatus.Active, EnrollDate = Ahora, Country = "US",
            CreatedBy = "seed", CreationDate = Ahora, LastUpdateDate = Ahora
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static SetLifetimeRankHandler Handler(AppDbContext db)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(Ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("admin-1");
        return new SetLifetimeRankHandler(db, usuario.Object, reloj.Object, new NoOpCacheService());
    }

    [Fact]
    public async Task El_rango_de_por_vida_se_guarda_con_la_hora_de_Nueva_York()
    {
        await using var db = await EscenarioAsync();

        var r = await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 1), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        (await db.MemberRankHistories.AsNoTracking().SingleAsync()).AchievedAt.Should().Be(Ahora);
    }

    [Fact]
    public async Task Bajar_el_rango_baja_el_de_por_vida_y_el_vigente()
    {
        await using var db = await EscenarioAsync();
        db.MemberRankHistories.Add(new MemberRankHistory { MemberId = "AMB-1", RankDefinitionId = 5, AchievedAt = Ahora.AddDays(-9), CreatedBy = "t" });
        await db.SaveChangesAsync();

        await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 2), CancellationToken.None);

        (await db.GetLifetimeRanksAsync(new[] { "AMB-1" }))["AMB-1"].RankDefinitionId.Should().Be(2);
        (await db.GetCurrentRankAsync("AMB-1"))!.RankDefinitionId.Should().Be(2);
        db.MemberRankHistories.Single(h => h.RankDefinitionId == 5).IsDeleted.Should().BeTrue("se conserva borrado logicamente");
    }

    [Fact]
    public async Task El_Rank_Achievement_no_paga_lo_fijado_a_mano_ni_reabre_lo_pagado()
    {
        await using var db = await EscenarioAsync();
        db.CommissionTypes.Add(new CommissionType
        {
            Id = RankAchievementBonus.FirstTypeId + 1, Name = "RAB Gold", CommissionCategoryId = RankAchievementBonus.CategoryId,
            LifeTimeRank = 2, IsActive = true, CreatedBy = "t"
        });
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = "AMB-1", CommissionTypeId = RankAchievementBonus.FirstTypeId + 1, Amount = 300m, CreatedBy = "t"
        });
        db.MemberRankAchievementStates.Add(new MemberRankAchievementState { MemberId = "AMB-1", HighestAwardedSortOrder = 2, CreatedBy = "t" });
        db.MemberRankStreaks.Add(new MemberRankStreak { MemberId = "AMB-1", RankDefinitionId = 5, StreakStart = Ahora, LastQualifiedDate = Ahora, CreatedBy = "t" });
        await db.SaveChangesAsync();

        await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 5), CancellationToken.None);
        var subir = db.MemberRankAchievementStates.Single();
        (subir.HighestAwardedSortOrder, subir.IsBaseline).Should().Be((5, true));
        db.MemberRankStreaks.Should().BeEmpty("Jade ya no esta abierto");

        await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 1), CancellationToken.None);
        var bajar = db.MemberRankAchievementStates.Single();
        (bajar.HighestAwardedSortOrder, bajar.IsBaseline).Should().Be((2, false), "Gold ya se pago: bajar no lo reabre");
    }

    [Fact]
    public async Task Queda_auditado_con_el_antes_y_el_despues()
    {
        await using var db = await EscenarioAsync();

        await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 2), CancellationToken.None);

        var a = db.AuditTracking.Single();
        (a.EntityName, a.EntityId, a.Action, a.ChangedBy, a.ChangedAt)
            .Should().Be((SetLifetimeRankHandler.AuditEntity, "AMB-1", SetLifetimeRankHandler.AuditAction, "admin-1", Ahora));
        a.NewValues.Should().Contain("\"LifetimeRankId\":2");
    }

    [Fact]
    public async Task Fijar_el_mismo_rango_no_cambia_nada()
    {
        await using var db = await EscenarioAsync();
        await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 2), CancellationToken.None);

        var r = await Handler(db).Handle(new SetLifetimeRankCommand("AMB-1", 2), CancellationToken.None);

        r.Value!.Changed.Should().BeFalse();
        db.MemberRankHistories.Should().ContainSingle();
    }
}
