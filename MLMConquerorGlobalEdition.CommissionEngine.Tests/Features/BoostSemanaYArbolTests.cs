using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateBoostBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.CommissionEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Features;

/// <summary>
/// Boost: la semana que se pide se lleva a su lunes (asi la marca de semana calculada la reconoce), una semana
/// que no ha cerrado se rechaza, el camino de cada alta es el de su nodo vigente del arbol de inscripcion y la
/// fecha de pago de la primera mitad sale del cierre de la semana, no del dia en que corre el calculo.
/// </summary>
public class BoostSemanaYArbolTests
{
    private static readonly DateTime Lunes = new(2026, 1, 12);   // semana del 12 al 18 de enero de 2026

    private static CalculateBoostBonusHandler Handler(AppDbContext db, DateTime ahora)
    {
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(ahora);
        var usuario = new Mock<ICurrentUserService>();
        usuario.Setup(u => u.UserId).Returns("system");
        return new CalculateBoostBonusHandler(db, reloj.Object, usuario.Object);
    }

    private static CommissionType Gold() => new()
    {
        Id = 26, CommissionCategoryId = 4, Name = "Boost Gold", IsActive = true, TriggerOrder = 1,
        NewMembers = 2, Amount = 600m, LifeTimeRank = 2, MaxEnrollmentTeamPointsPerBranch = 1.0, CreatedBy = "t",
    };

    /// <summary>GOLD (rango 2) con dos altas Elite el miercoles de la semana, cada una en su pierna.</summary>
    private static async Task<AppDbContext> SemanaConDosAltasAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(Gold());
        db.RankDefinitions.Add(new RankDefinition { Id = 1, Name = "Gold", SortOrder = 2, CreatedBy = "t" });
        db.MemberRankHistories.Add(new MemberRankHistory { MemberId = "GOLD", RankDefinitionId = 1, AchievedAt = Lunes.AddMonths(-2), CreatedBy = "t" });
        db.Products.Add(new Product
        {
            Id = "ELITE", Name = "Elite", Description = "", ImageUrl = "", MonthlyFee = 99, SetupFee = 0,
            MembershipLevelId = 3, IsActive = true, CreatedBy = "t",
        });
        db.GenealogyTree.Add(new GenealogyEntity { Id = "g-gold", MemberId = "GOLD", HierarchyPath = "/GOLD/", Level = 1, CreatedBy = "t" });
        foreach (var id in new[] { "N1", "N2" })
        {
            Alta(db, id, Lunes.AddDays(2));
            db.GenealogyTree.Add(new GenealogyEntity { Id = $"g-{id}", MemberId = id, HierarchyPath = $"/GOLD/{id}/", Level = 2, CreatedBy = "t" });
        }
        await db.SaveChangesAsync();
        return db;
    }

    private static void Alta(AppDbContext db, string id, DateTime fecha)
    {
        db.MemberProfiles.Add(new MemberProfile
        {
            MemberId = id, FirstName = id, LastName = "X", MemberType = MemberType.Ambassador,
            Status = MemberAccountStatus.Active, EnrollDate = fecha, Country = "US", CreatedBy = "t",
        });
        db.Orders.Add(new Orders
        {
            Id = $"O-{id}", MemberId = id, Status = OrderStatus.Completed, TotalAmount = 99, OrderDate = fecha, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = $"O-{id}", ProductId = "ELITE", Quantity = 1, UnitPrice = 99, CreatedBy = "t" });
    }

    [Fact]
    public async Task Una_fecha_que_no_es_lunes_se_lleva_al_lunes_de_su_semana_y_no_se_paga_dos_veces()
    {
        await using var db = await SemanaConDosAltasAsync();

        var miercoles = await Handler(db, Lunes.AddDays(9)).Handle(new CalculateBoostBonusCommand(Lunes.AddDays(2)), CancellationToken.None);
        var conLunes  = await Handler(db, Lunes.AddDays(9)).Handle(new CalculateBoostBonusCommand(Lunes), CancellationToken.None);

        miercoles.IsSuccess.Should().BeTrue();
        miercoles.Value!.PeriodDate.Should().Be(Lunes);
        conLunes.ErrorCode.Should().Be("ALREADY_CALCULATED");
        db.CommissionEarnings.Where(e => e.Status == CommissionEarningStatus.Pending).Sum(e => e.Amount).Should().Be(300m);
        db.CommissionEarnings.Should().OnlyContain(e => e.PeriodDate == Lunes);
    }

    [Fact]
    public async Task Una_semana_que_no_ha_cerrado_se_rechaza()
    {
        await using var db = await SemanaConDosAltasAsync();

        var r = await Handler(db, Lunes.AddDays(6).AddHours(23)).Handle(new CalculateBoostBonusCommand(Lunes), CancellationToken.None);

        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be("WEEK_NOT_CLOSED");
        db.CommissionEarnings.Should().BeEmpty();
        db.CommissionPeriodRuns.Should().BeEmpty();
    }

    [Fact]
    public async Task Sin_fecha_calcula_la_ultima_semana_cerrada()
    {
        await using var db = await SemanaConDosAltasAsync();

        var r = await Handler(db, Lunes.AddDays(9)).Handle(new CalculateBoostBonusCommand(null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.PeriodDate.Should().Be(Lunes);
    }

    [Fact]
    public async Task El_camino_de_un_alta_es_el_de_su_nodo_vigente()
    {
        await using var db = await SemanaConDosAltasAsync();
        // N2 tenia antes un nodo bajo OTRO (sin rango); el vigente (mas reciente) es el de GOLD. El viejo se guardo
        // primero, asi su fecha de creacion es anterior.
        var viejo = db.GenealogyTree.Single(g => g.MemberId == "N2");
        db.GenealogyTree.Remove(viejo);
        await db.SaveChangesAsync();
        db.GenealogyTree.Add(new GenealogyEntity { Id = "a-viejo", MemberId = "N2", HierarchyPath = "/OTRO/N2/", Level = 2, CreatedBy = "t" });
        await db.SaveChangesAsync();
        await Task.Delay(20);
        db.GenealogyTree.Add(new GenealogyEntity { Id = "z-nuevo", MemberId = "N2", HierarchyPath = "/GOLD/N2/", Level = 2, CreatedBy = "t" });
        await db.SaveChangesAsync();

        var r = await Handler(db, Lunes.AddDays(9)).Handle(new CalculateBoostBonusCommand(Lunes), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.TotalAmountCalculated.Should().Be(600m, "las dos altas cuentan para GOLD por el nodo vigente de N2");
    }

    [Fact]
    public async Task La_primera_mitad_se_paga_segun_el_cierre_de_la_semana_y_no_segun_el_dia_del_calculo()
    {
        await using var db = await SemanaConDosAltasAsync();

        // Se calcula con mes de atraso (20 de febrero): el cierre es el lunes 19 de enero, se paga el 15 de febrero.
        await Handler(db, new DateTime(2026, 2, 20, 9, 0, 0)).Handle(new CalculateBoostBonusCommand(Lunes), CancellationToken.None);

        var primera = db.CommissionEarnings.Single(e => e.Notes == "boost-qualification-50pct");
        primera.PaymentDate.Should().Be(new DateTime(2026, 2, 15));
    }
}
