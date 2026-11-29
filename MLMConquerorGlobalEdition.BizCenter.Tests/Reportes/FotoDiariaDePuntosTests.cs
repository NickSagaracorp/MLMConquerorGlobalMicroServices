using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.Repository.Services.Teams;

namespace MLMConquerorGlobalEdition.BizCenter.Tests.Reportes;

/// <summary>
/// La foto diaria de puntos en las pantallas: los 45 dias del Daily Residual con la fila de ahora en vivo, y los
/// arboles en un dia pasado con los puntos y el estado de cada nodo ese dia. Contra SQL Server, la tabla particionada:
/// reescribir un dia lo reemplaza y el de hace mas de 45 dias sale.
/// </summary>
public class FotoDiariaDePuntosTests
{
    private static readonly DateTime Hoy = ReportesDb.Base;

    private static DailyPointsHistoryService Servicio(AppDbContext db) => new(
        db, new RankQualificationService(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db)),
        new RelojFijo(Hoy));

    private static DailyPointsSnapshot Foto(string id, DateTime dia, int izquierda = 0, int derecha = 0,
        int personales = 0, int inscripcion = 0, MemberAccountStatus estado = MemberAccountStatus.Active,
        int? nivel = 3, int? rango = null, decimal ganado = 0) => new()
    {
        MemberId = id, SnapshotDate = dia.Date, LeftLegPoints = izquierda, RightLegPoints = derecha,
        PersonalPoints = personales, EnrollmentPoints = inscripcion, AccountStatus = estado, MembershipLevelId = nivel,
        QualifiedRankId = rango, ResidualAmount = ganado, MeetsGate = rango is not null,
        EligibleDualTeamPoints = rango is null ? 0 : izquierda + derecha
    };

    [Fact]
    public async Task El_historial_trae_la_fila_de_ahora_y_los_45_dias_del_mas_nuevo_al_mas_viejo()
    {
        await using var db = ReportesDb.Nueva();
        ReportesDb.Miembro(db, "A");
        db.RankDefinitions.Add(new RankDefinition { Id = 2, Name = "Gold", SortOrder = 2, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
        db.MemberStatistics.Add(new MemberStatisticEntity { MemberId = "A", EnrollmentPoints = 30 });
        db.DailyPointsSnapshots.AddRange(
            Foto("A", Hoy.AddDays(-1), izquierda: 50, derecha: 40, rango: 2, ganado: 10m),
            Foto("A", Hoy.AddDays(-2), izquierda: 45, derecha: 40, estado: MemberAccountStatus.Inactive, nivel: null),
            Foto("A", Hoy.AddDays(-44), izquierda: 1),
            Foto("A", Hoy.AddDays(-45), izquierda: 9),   // fuera de los 45 dias
            Foto("B", Hoy.AddDays(-1), izquierda: 7));
        await db.SaveChangesAsync();

        var h = await Servicio(db).GetHistoryAsync("A");

        h.Now!.IsLive.Should().BeTrue();
        h.Now.ResidualAmount.Should().BeNull("el dia de hoy todavia no se calcula");
        h.Now.EnrollmentPoints.Should().Be(30);
        h.Days.Select(d => d.Date).Should().Equal(Hoy.Date.AddDays(-1), Hoy.Date.AddDays(-2), Hoy.Date.AddDays(-44));
        h.Days[0].QualifiedRankName.Should().Be("Gold");
        h.Days[0].ResidualAmount.Should().Be(10m);
        h.Days[0].LeftLegPoints.Should().Be(50);
        h.Days[1].QualifiedRankName.Should().BeNull();
        h.Days[1].AccountStatus.Should().Be("Inactive");
        h.Days[1].HasActiveMembership.Should().BeFalse();
    }

    [Fact]
    public async Task El_arbol_binario_de_un_dia_pasado_muestra_los_puntos_y_el_estado_de_ese_dia()
    {
        await using var db = ReportesDb.Nueva();
        var ayer = Hoy.AddDays(-1);
        db.DailyPointsSnapshots.AddRange(
            Foto("R", ayer, izquierda: 100, derecha: 80, personales: 6),
            Foto("L", ayer, izquierda: 30, derecha: 20, estado: MemberAccountStatus.Terminated),   // pierna cancelada
            Foto("LL", ayer, izquierda: 5, nivel: null));
        await db.SaveChangesAsync();
        var vista = new DualTreeNodeView
        {
            MemberId = "R", Points = 999, StatusCode = "qualified",
            LeftChild = new DualTreeChildView
            {
                MemberId = "L", Points = 999, StatusCode = "qualified",
                LeftChild = new DualTreeGrandchildView { MemberId = "LL", Points = 999, StatusCode = "qualified" }
            },
            RightChild = new DualTreeChildView { MemberId = "N", Points = 999, StatusCode = "qualified" }   // entro despues
        };

        await Servicio(db).ApplyToDualTreeAsync(vista, ayer);

        (vista.Points, vista.PersonalPoints, vista.StatusCode).Should().Be((180, 6, "qualified"));
        (vista.LeftChild.Points, vista.LeftChild.StatusCode).Should().Be((50, "cancelled"));
        (vista.LeftChild.LeftChild!.Points, vista.LeftChild.LeftChild.StatusCode).Should().Be((5, "unqualified"));
        (vista.RightChild.Points, vista.RightChild.StatusCode).Should().Be((0, "unqualified"));
        (await Servicio(db).GetLegsAsync("R", ayer)).Should().Be((100, 80));
        (await Servicio(db).GetLegsAsync("R", Hoy.AddDays(-3))).Should().BeNull();
    }

    [Fact]
    public async Task Las_piernas_de_un_dia_pasado_traen_el_tope_del_rango_que_perseguia_ese_dia_igual_en_los_dos_portales()
    {
        // R perseguia Titanium ayer (tope 175 por pierna); hoy persigue otro: el tope del dia pasado es el de ayer.
        await using var db = ReportesDb.Nueva();
        var ayer = Hoy.AddDays(-1);
        db.RankDefinitions.Add(new RankDefinition { Id = 4, Name = "Titanium", SortOrder = 4, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
        db.RankRequirements.Add(new RankRequirement
        {
            RankDefinitionId = 4, LevelNo = 1, TeamPoints = 350, MaxTeamPointsPerBranch = 0.5, EnrollmentTeam = 175,
            MaxEnrollmentTeamPointsPerBranch = 0.5, RankDescription = "T", CurrentRankDescription = "T", CreatedBy = "t"
        });
        var foto = Foto("R", ayer, izquierda: 100, derecha: 80);
        foto.PursuedRankId = 4;
        db.DailyPointsSnapshots.AddRange(foto, Foto("S", ayer, izquierda: 3, derecha: 2));
        await db.SaveChangesAsync();

        (await Servicio(db).GetLegsWithCapAsync("R", ayer)).Should().Be(new PiernasDelDia(100, 80, 175, "Titanium"));
        (await Servicio(db).GetLegsWithCapAsync("S", ayer)).Should().Be(new PiernasDelDia(3, 2, 0, null), "sin rango perseguido, sin tope");
        (await Servicio(db).GetLegsWithCapAsync("R", Hoy.AddDays(-3))).Should().Be(new PiernasDelDia(0, 0, 0, null), "sin foto ese dia");

        // El BizCenter devuelve lo mismo que el admin para un dia pasado (antes, sin tope; el admin, con el de hoy).
        var dual = new Mock<IDualTeamService>(MockBehavior.Strict);
        var stats = await new MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetDualTreeStats.GetDualTreeStatsHandler(
                dual.Object, Mock.Of<MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService>(), Servicio(db))
            .Handle(new MLMConquerorGlobalEdition.BizCenter.Features.Teams.GetDualTreeStats.GetDualTreeStatsQuery("R", ayer), CancellationToken.None);
        (stats.Value!.LeftLegPoints, stats.Value.RightLegPoints, stats.Value.NextRankLegCap, stats.Value.NextRankName)
            .Should().Be((100m, 80m, 175, "Titanium"));
    }

    [Fact]
    public async Task El_visualizador_de_un_dia_pasado_muestra_los_puntos_de_inscripcion_de_ese_dia()
    {
        await using var db = ReportesDb.Nueva();
        var ayer = Hoy.AddDays(-1);
        db.DailyPointsSnapshots.AddRange(
            Foto("B", ayer, inscripcion: 42, estado: MemberAccountStatus.Suspended),
            Foto("C", ayer, inscripcion: 7));
        await db.SaveChangesAsync();
        var hijos = new List<EnrollmentVisualizerChildView>
        {
            new() { MemberId = "B", Points = 1, StatusCode = "Q" },
            new() { MemberId = "C", Points = 1, StatusCode = "C" },
            new() { MemberId = "D", Points = 1, StatusCode = "Q" }
        };

        await Servicio(db).ApplyToVisualizerAsync(hijos, ayer);

        hijos.Select(h => (h.MemberId, h.Points, h.StatusCode)).Should().Equal(("B", 42, "U"), ("C", 7, "Q"), ("D", 0, "Q"));
        (await Servicio(db).GetDaysAsync("B")).Should().Equal(ayer.Date);
    }

    [SqlServerFact]
    public Task En_SQL_Server_reescribir_un_dia_lo_reemplaza_y_el_de_hace_mas_de_45_dias_sale() => SqlServerReportes.ConReintentoAsync(async () =>
    {
        await using var db = SqlServerReportes.Db();
        await using var tx = await db.Database.BeginTransactionAsync();
        var escritor = new DailyPointsSnapshotWriter(db);
        var (a, b) = (SqlServerReportes.NuevoId(), SqlServerReportes.NuevoId());
        var dia = new DateTime(2031, 3, 1);

        await escritor.WriteAsync(dia, new[] { Foto(a, dia, izquierda: 1), Foto(b, dia, izquierda: 1) });
        await escritor.WriteAsync(dia, new[] { Foto(a, dia, izquierda: 2) });
        await escritor.WriteAsync(dia.AddDays(1), new[] { Foto(a, dia, izquierda: 3) });

        var filas = await db.DailyPointsSnapshots.AsNoTracking().Where(s => s.MemberId == a || s.MemberId == b)
            .OrderBy(s => s.SnapshotDate).Select(s => new { s.MemberId, s.SnapshotDate, s.LeftLegPoints }).ToListAsync();
        filas.Should().Equal(
            new { MemberId = a, SnapshotDate = dia, LeftLegPoints = 2 },
            new { MemberId = a, SnapshotDate = dia.AddDays(1), LeftLegPoints = 3 });

        // 45 dias despues del primero, el primero sale (el segundo sigue): vaciar y fundir particiones.
        var ultima = Foto(a, dia, izquierda: 4);
        (ultima.EnrollmentSponsorId, ultima.DualUplineId, ultima.DualSide, ultima.PursuedRankId) = (b, b, TreeSide.Right, 3);
        (ultima.DualTeamPointsToUpline, ultima.EnrollmentPointsToUpline, ultima.DualTeamSize, ultima.CurrentYearIncomeGrowth) = (175, 88, 9, 1.5m);
        await escritor.WriteAsync(dia.AddDays(45), new[] { ultima });
        (await db.DailyPointsSnapshots.AsNoTracking().Where(s => s.MemberId == a).Select(s => s.SnapshotDate).ToListAsync())
            .Should().BeEquivalentTo(new[] { dia.AddDays(1), dia.AddDays(45) });

        // Las columnas de los arboles y de las estadisticas viajan en la carga masiva.
        var leida = await db.DailyPointsSnapshots.AsNoTracking().SingleAsync(s => s.MemberId == a && s.SnapshotDate == dia.AddDays(45));
        (leida.EnrollmentSponsorId, leida.DualUplineId, leida.DualSide, leida.PursuedRankId).Should().Be((b, b, TreeSide.Right, 3));
        (leida.DualTeamPointsToUpline, leida.EnrollmentPointsToUpline, leida.DualTeamSize, leida.CurrentYearIncomeGrowth).Should().Be((175, 88, 9, 1.5m));
        var anterior = await db.DailyPointsSnapshots.AsNoTracking().SingleAsync(s => s.MemberId == a && s.SnapshotDate == dia.AddDays(1));
        (anterior.DualUplineId, anterior.DualSide).Should().Be(((string?)null, (TreeSide?)null));

        // Una particion por dia: el primero conservado es una frontera y no queda ninguna anterior.
        var fronteras = await db.Database.SqlQueryRaw<DateTime>("""
            SELECT CAST(v.value AS datetime2) AS Value FROM sys.partition_range_values v
            JOIN sys.partition_functions f ON f.function_id = v.function_id
            WHERE f.name = 'pf_DailyPointsSnapshots'
            """).ToListAsync();
        fronteras.Min().Should().Be(dia.AddDays(1));
        fronteras.Should().Contain(dia.AddDays(45 + DailyPointsSnapshotWriter.DiasAdelantados));

        await tx.RollbackAsync();
    });
}
