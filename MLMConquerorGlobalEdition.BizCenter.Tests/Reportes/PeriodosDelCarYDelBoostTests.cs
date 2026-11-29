using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;

namespace MLMConquerorGlobalEdition.BizCenter.Tests.Reportes;

/// <summary>
/// Las pantallas del Car (por mes) y del Boost (por semana) se pueden recorrer hacia atras y cada periodo se ve con
/// los datos de entonces: si califico, cuanto se le pago y que altas le contaron, con la misma regla que el motor.
/// </summary>
public class PeriodosDelCarYDelBoostTests
{
    private static readonly RelojFijo Reloj   = new(new DateTime(2026, 3, 25, 12, 0, 0)); // miercoles
    private static readonly DateTime  Febrero = new(2026, 2, 1);
    private static readonly DateTime  Lunes9  = new(2026, 3, 9);

    public sealed record Ids(string Yo, string B, string C, string G, string N1, string N2, string N3);

    private static Ids Fijos() => new("YO", "B", "C", "G", "N1", "N2", "N3");

    private static async Task CambiarEstadoAsync(AppDbContext db, MembershipSubscription s, MembershipStatus nuevo, DateTime cuando)
    {
        db.MembershipStatusHistories.Add(new MembershipStatusHistory
        {
            MemberId = s.MemberId, SubscriptionId = s.Id, MembershipLevelId = s.MembershipLevelId,
            OldStatus = s.SubscriptionStatus, NewStatus = nuevo, ChangedAt = cuando, CreatedBy = "prueba"
        });
        s.SubscriptionStatus = nuevo;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Yo (Elite desde diciembre) con B y C (Elite desde enero) en su equipo; C se cancela el 5 de marzo.
    /// </summary>
    public static async Task EquipoDelCarAsync(AppDbContext db, Ids id)
    {
        ReportesDb.Miembro(db, id.Yo, alta: new DateTime(2025, 12, 1));
        ReportesDb.Miembro(db, id.B, id.Yo, alta: new DateTime(2026, 1, 1));
        ReportesDb.Miembro(db, id.C, id.Yo, alta: new DateTime(2026, 1, 1));
        ReportesDb.Nodo(db, id.Yo, null, ReportesDb.Ruta(id.Yo), 1);
        ReportesDb.Nodo(db, id.B, id.Yo, ReportesDb.Ruta(id.Yo, id.B), 2);
        ReportesDb.Nodo(db, id.C, id.Yo, ReportesDb.Ruta(id.Yo, id.C), 2);
        ReportesDb.Suscripcion(db, id.Yo, 3, MembershipStatus.Active, new DateTime(2025, 12, 1));
        ReportesDb.Suscripcion(db, id.B, 3, MembershipStatus.Active, new DateTime(2026, 1, 1));
        var c = ReportesDb.Suscripcion(db, id.C, 3, MembershipStatus.Active, new DateTime(2026, 1, 1));
        await db.SaveChangesAsync();
        await CambiarEstadoAsync(db, c, MembershipStatus.Cancelled, new DateTime(2026, 3, 5));
    }

    private static void TipoCar(AppDbContext db) => db.CommissionTypes.Add(new CommissionType
    {
        Id = 85, CommissionCategoryId = 4, Name = "Car Bonus", IsActive = true,
        PersonalPoints = 6, TeamPoints = 12, Amount = 500m, CreatedBy = "prueba"
    });

    [Fact]
    public async Task El_Car_de_un_mes_pasado_se_ve_con_el_equipo_activo_al_cierre_de_ese_mes()
    {
        await using var db = ReportesDb.Nueva();
        TipoCar(db);
        var id = Fijos();
        await EquipoDelCarAsync(db, id);
        var servicio = new CommissionsService(db, Reloj);

        var febrero = await servicio.GetCarBonusStatsAsync(id.Yo, Febrero);
        var marzo   = await servicio.GetCarBonusStatsAsync(id.Yo);

        (febrero.Month, febrero.IsCurrent, febrero.TotalPoints, febrero.PersonalPoints, febrero.Qualified)
            .Should().Be((Febrero, false, 12m, 6, true), "en febrero B y C estaban activos");
        (febrero.Calculated, febrero.PaidAmount).Should().Be((false, 0m));
        febrero.FirstMonth.Should().Be(new DateTime(2025, 12, 1), "se puede navegar hasta el mes del alta");
        (marzo.Month, marzo.IsCurrent, marzo.TotalPoints, marzo.Qualified)
            .Should().Be((new DateTime(2026, 3, 1), true, 6m, false), "en marzo C ya esta cancelado");

        (await servicio.GetCarBonusAmbassadorsAsync(id.Yo, Febrero)).Select(a => a.MemberId)
            .Should().BeEquivalentTo(new[] { id.B, id.C });
        (await servicio.GetCarBonusAmbassadorsAsync(id.Yo, null)).Select(a => a.MemberId)
            .Should().Equal(id.B);
        (await servicio.GetCarBonusBranchAsync(id.C, Febrero)).Members.Should().HaveCount(1);
        (await servicio.GetCarBonusBranchAsync(id.C, null)).Members.Should().BeEmpty();
    }

    [Fact]
    public async Task El_Car_de_un_mes_ya_calculado_dice_lo_que_se_pago()
    {
        await using var db = ReportesDb.Nueva();
        TipoCar(db);
        var id = Fijos();
        await EquipoDelCarAsync(db, id);
        db.CommissionEarnings.Add(new CommissionEarning
        {
            BeneficiaryMemberId = id.Yo, CommissionTypeId = 85, Amount = 500m, Status = CommissionEarningStatus.Pending,
            EarnedDate = new DateTime(2026, 3, 1, 5, 0, 0), PeriodDate = Febrero, CreatedBy = "prueba"
        });
        await db.SaveChangesAsync();

        var febrero = await new CommissionsService(db, Reloj).GetCarBonusStatsAsync(id.Yo, Febrero);

        (febrero.Calculated, febrero.PaidAmount).Should().Be((true, 500m));
    }

    /// <summary>
    /// Boost: Gold pide rango 3 y Platinum 4, 2 altas cada uno y a lo mas 1 por pierna. Yo es Platinum y G (su
    /// pierna) es Gold. En la semana del 9 entran N1 bajo G, y N2 y N3 directo bajo Yo.
    /// </summary>
    public static async Task SemanaDelBoostAsync(AppDbContext db, Ids id, bool sembrarTiposYRangos = true)
    {
        if (sembrarTiposYRangos)
        {
            db.CommissionTypes.AddRange(
                new CommissionType { Id = 50, CommissionCategoryId = 5, Name = "Boost Gold", IsActive = true, TriggerOrder = 1,
                    NewMembers = 2, Amount = 600m, LifeTimeRank = 3, MaxEnrollmentTeamPointsPerBranch = 0.5, CreatedBy = "prueba" },
                new CommissionType { Id = 51, CommissionCategoryId = 5, Name = "Boost Platinum", IsActive = true, TriggerOrder = 1,
                    NewMembers = 2, Amount = 1200m, LifeTimeRank = 4, MaxEnrollmentTeamPointsPerBranch = 0.5, CreatedBy = "prueba" });
            db.RankDefinitions.AddRange(
                new RankDefinition { Id = 3, Name = "Gold", SortOrder = 3, CreatedBy = "prueba" },
                new RankDefinition { Id = 4, Name = "Platinum", SortOrder = 4, CreatedBy = "prueba" });
        }
        var gold     = await RangoAsync(db, 3);
        var platinum = await RangoAsync(db, 4);
        db.MemberRankHistories.AddRange(
            new MemberRankHistory { MemberId = id.Yo, RankDefinitionId = platinum, AchievedAt = new DateTime(2025, 6, 1), CreatedBy = "prueba" },
            new MemberRankHistory { MemberId = id.G,  RankDefinitionId = gold,     AchievedAt = new DateTime(2025, 6, 1), CreatedBy = "prueba" });

        ReportesDb.Miembro(db, id.Yo, alta: new DateTime(2025, 1, 15));
        ReportesDb.Miembro(db, id.G, id.Yo, alta: new DateTime(2025, 2, 1));
        ReportesDb.Nodo(db, id.Yo, null, ReportesDb.Ruta(id.Yo), 1);
        ReportesDb.Nodo(db, id.G, id.Yo, ReportesDb.Ruta(id.Yo, id.G), 2);
        foreach (var (alta, ruta, dia) in new[]
                 {
                     (id.N1, ReportesDb.Ruta(id.Yo, id.G, id.N1), 10),
                     (id.N2, ReportesDb.Ruta(id.Yo, id.N2), 11),
                     (id.N3, ReportesDb.Ruta(id.Yo, id.N3), 12)
                 })
        {
            var fecha = new DateTime(2026, 3, dia, 9, 0, 0);
            ReportesDb.Miembro(db, alta, alta == id.N1 ? id.G : id.Yo, alta: fecha);
            ReportesDb.Nodo(db, alta, alta == id.N1 ? id.G : id.Yo, ruta, ruta.Count(ch => ch == '/') - 1);
            ReportesDb.Suscripcion(db, alta, 3, MembershipStatus.Active, fecha);
            ReportesDb.Orden(db, alta, fecha, 1, 3);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>El Id del rango con ese orden (en SQL Server los rangos ya existen).</summary>
    private static async Task<int> RangoAsync(AppDbContext db, int orden) =>
        db.RankDefinitions.Local.FirstOrDefault(d => d.SortOrder == orden)?.Id
        ?? await db.RankDefinitions.Where(d => d.SortOrder == orden).Select(d => d.Id).FirstAsync();

    [Fact]
    public async Task El_Boost_de_una_semana_pasada_cuenta_las_altas_como_el_motor()
    {
        await using var db = ReportesDb.Nueva();
        var id = Fijos();
        await SemanaDelBoostAsync(db, id);
        var servicio = new CommissionsService(db, Reloj);

        var semana = await servicio.GetBoostBonusWeekStatsAsync(id.Yo, Lunes9.AddDays(3));

        (semana.WeekStart, semana.IsCurrent, semana.LifetimeRankName).Should().Be((Lunes9, false, "Platinum"));
        semana.GoldCount.Should().Be(2, "N1 le cuenta a G, que es el primer Gold de su camino; N2 y N3 a Yo");
        semana.PlatinumCount.Should().Be(3, "para Platinum se sigue subiendo por encima de G");
        (semana.GoldQualified, semana.PlatinumQualified).Should().Be((true, true));
        (semana.Calculated, semana.PaidAmount).Should().Be((false, 0m));
        semana.FirstWeek.Should().Be(new DateTime(2025, 1, 13), "el lunes de la semana del alta");

        var altas = await servicio.GetBoostBonusEnrollmentsAsync(id.Yo, Lunes9);
        altas.GoldEnrollments.ToDictionary(a => a.MemberId, a => a.CountsForMe)
            .Should().BeEquivalentTo(new Dictionary<string, bool> { [id.N1] = false, [id.N2] = true, [id.N3] = true });
        altas.PlatinumEnrollments.Should().OnlyContain(a => a.CountsForMe).And.HaveCount(3);

        var anterior = await servicio.GetBoostBonusWeekStatsAsync(id.Yo, Lunes9.AddDays(-7));
        (anterior.GoldCount, anterior.GoldQualified, anterior.PlatinumQualified).Should().Be((0, false, false));
    }

    [Fact]
    public async Task El_Boost_de_una_semana_ya_calculada_dice_lo_que_se_genero()
    {
        await using var db = ReportesDb.Nueva();
        var id = Fijos();
        await SemanaDelBoostAsync(db, id);
        db.CommissionEarnings.AddRange(
            new CommissionEarning { BeneficiaryMemberId = id.Yo, CommissionTypeId = 51, Amount = 600m,
                Status = CommissionEarningStatus.Pending, EarnedDate = Lunes9.AddDays(7), PeriodDate = Lunes9, CreatedBy = "prueba" },
            new CommissionEarning { BeneficiaryMemberId = id.Yo, CommissionTypeId = 51, Amount = 600m,
                Status = CommissionEarningStatus.OnHold, EarnedDate = Lunes9.AddDays(7), PeriodDate = Lunes9, CreatedBy = "prueba" },
            new CommissionEarning { BeneficiaryMemberId = id.Yo, CommissionTypeId = 50, Amount = 99m,
                Status = CommissionEarningStatus.Cancelled, EarnedDate = Lunes9.AddDays(7), PeriodDate = Lunes9, CreatedBy = "prueba" });
        await db.SaveChangesAsync();

        var semana = await new CommissionsService(db, Reloj).GetBoostBonusWeekStatsAsync(id.Yo, Lunes9);

        (semana.Calculated, semana.PaidAmount).Should().Be((true, 1200m), "las dos mitades, sin lo cancelado");
    }

    [SqlServerFact]
    public Task En_SQL_Server_el_Car_y_el_Boost_por_periodo_se_traducen_y_dan_lo_mismo() => SqlServerReportes.ConReintentoAsync(async () =>
    {
        await using var db = SqlServerReportes.Db();
        await using var tx = await db.Database.BeginTransactionAsync();
        var car = new Ids(SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId(),
            SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId());
        await EquipoDelCarAsync(db, car);
        var servicio = new CommissionsService(db, Reloj);

        (await servicio.GetCarBonusStatsAsync(car.Yo, Febrero)).TotalPoints.Should().Be(12m);
        (await servicio.GetCarBonusStatsAsync(car.Yo, null)).TotalPoints.Should().Be(6m);
        (await servicio.GetCarBonusAmbassadorsAsync(car.Yo, Febrero)).Should().HaveCount(2);

        var boost = new Ids(SqlServerReportes.NuevoId(), "-", "-", SqlServerReportes.NuevoId(),
            SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId());
        await SemanaDelBoostAsync(db, boost, sembrarTiposYRangos: false);
        var semana = await servicio.GetBoostBonusWeekStatsAsync(boost.Yo, Lunes9);
        var altas  = await servicio.GetBoostBonusEnrollmentsAsync(boost.Yo, Lunes9);

        semana.WeekStart.Should().Be(Lunes9);
        altas.GoldEnrollments.Select(a => a.MemberId).Should().BeEquivalentTo(new[] { boost.N1, boost.N2, boost.N3 });

        await tx.RollbackAsync();
    });
}
