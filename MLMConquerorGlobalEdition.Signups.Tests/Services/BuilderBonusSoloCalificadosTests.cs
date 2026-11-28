using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Teams;
using MLMConquerorGlobalEdition.SignupAPI.Services;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Services;

/// <summary>
/// Plan de compensacion, p. 7: el Builder Bonus se paga "al primer Lifestyle Ambassador Calificado
/// de la linea de inscripcion, por rango de por vida; los niveles sin pagar suben al siguiente".
/// Un upline no calificado no cobra, y su diferencial lo cobra el siguiente calificado.
/// </summary>
public class BuilderBonusSoloCalificadosTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27, 12, 0, 0);

    /// <summary>
    /// Linea: TOP (Titanium) → MID (Platinum) → SPONSOR (Gold) → nuevo miembro Elite.
    /// Builder Elite por rango de por vida: Silver 10, Gold 20, Platinum 30, Titanium 40.
    /// </summary>
    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.RankDefinitions.AddRange(
            new RankDefinition { Id = 1, Name = "Silver",   SortOrder = 1, CreatedBy = "t" },
            new RankDefinition { Id = 2, Name = "Gold",     SortOrder = 2, CreatedBy = "t" },
            new RankDefinition { Id = 3, Name = "Platinum", SortOrder = 3, CreatedBy = "t" },
            new RankDefinition { Id = 4, Name = "Titanium", SortOrder = 4, CreatedBy = "t" });
        db.MemberRankHistories.AddRange(
            new MemberRankHistory { MemberId = "AMB-SPONSOR", RankDefinitionId = 2, AchievedAt = Ahora, CreatedBy = "t" },
            new MemberRankHistory { MemberId = "AMB-MID",     RankDefinitionId = 3, AchievedAt = Ahora, CreatedBy = "t" },
            new MemberRankHistory { MemberId = "AMB-TOP",     RankDefinitionId = 4, AchievedAt = Ahora, CreatedBy = "t" });
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = "AMB-SPONSOR", ParentMemberId = "AMB-MID",
            HierarchyPath = "/AMB-TOP/AMB-MID/AMB-SPONSOR/", Level = 3, CreatedBy = "t",
        });
        foreach (var (id, rango, monto) in new[] { (47, 1, 10m), (48, 2, 20m), (49, 3, 30m), (50, 4, 40m) })
        {
            db.CommissionTypes.Add(new CommissionType
            {
                Id = id, Name = $"Builder Bonus Elite – {rango}", CommissionCategoryId = 6,
                IsActive = true, IsSponsorBonus = true, LevelNo = 3, LifeTimeRank = rango,
                Amount = monto, PaymentDelayDays = 4, CreatedBy = "t",
            });
        }
        db.Products.Add(new Product
        {
            Id = "prod-elite", Name = "Elite", Description = "Elite", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m,
            MembershipLevelId = 3, QualificationPoins = 6, IsActive = true, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = "order-1", ProductId = "prod-elite", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
        await db.SaveChangesAsync();
        return db;
    }

    private static Dictionary<string, decimal> PorBeneficiario(AppDbContext db) =>
        db.CommissionEarnings.Local.Concat(db.CommissionEarnings)
            .DistinctBy(e => (e.BeneficiaryMemberId, e.CommissionTypeId))
            .GroupBy(e => e.BeneficiaryMemberId)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

    [Fact]
    public async Task Con_todos_calificados_cada_uno_cobra_su_diferencial()
    {
        await using var db = await EscenarioAsync();
        var servicio = new SponsorBonusService(db, new Calificacion());

        await servicio.ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        var pagos = PorBeneficiario(db);
        pagos["AMB-SPONSOR"].Should().Be(20m);
        pagos["AMB-MID"].Should().Be(10m);
        pagos["AMB-TOP"].Should().Be(10m);
    }

    [Fact]
    public async Task Un_upline_no_calificado_no_cobra_y_su_parte_sube_al_siguiente_calificado()
    {
        await using var db = await EscenarioAsync();
        var servicio = new SponsorBonusService(db, new Calificacion("AMB-MID"));

        await servicio.ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        var pagos = PorBeneficiario(db);
        pagos.Should().NotContainKey("AMB-MID");
        pagos["AMB-SPONSOR"].Should().Be(20m);
        pagos["AMB-TOP"].Should().Be(20m, "cobra su Titanium (40) menos lo pagado debajo (20): los 10 del Platinum suben");
    }

    [Fact]
    public async Task Si_el_que_inscribe_no_esta_calificado_su_builder_sube()
    {
        await using var db = await EscenarioAsync();
        var servicio = new SponsorBonusService(db, new Calificacion("AMB-SPONSOR"));

        await servicio.ComputeAsync("AMB-SPONSOR", "MBR-NEW", "order-1", 99m, "t", Ahora, CancellationToken.None);
        await db.SaveChangesAsync();

        var pagos = PorBeneficiario(db);
        pagos.Should().NotContainKey("AMB-SPONSOR");
        pagos["AMB-MID"].Should().Be(30m);
        pagos["AMB-TOP"].Should().Be(10m);
    }

    [Fact]
    public async Task El_barrido_de_cada_10_minutos_aplica_la_misma_regla()
    {
        // Sin la regla en el barrido, este volveria a pagar a los no calificados que el alta salto.
        await using var db = await EscenarioAsync();
        db.MemberProfiles.Add(new MLMConquerorGlobalEdition.Domain.Entities.Member.MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "MBR-NEW", FirstName = "Nuevo", LastName = "Miembro",
            Country = "US", SponsorMemberId = "AMB-SPONSOR", CreatedBy = "t",
        });
        db.Orders.Add(new Orders
        {
            Id = "order-1", MemberId = "MBR-NEW", OrderNo = "O-1", TotalAmount = 99m,
            Status = OrderStatus.Completed,
            OrderDate = Ahora, CreationDate = Ahora.AddHours(-1), CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        var barrido = new MLMConquerorGlobalEdition.SignupAPI.Jobs.BuilderBonusSweepJob(
            db, new Reloj(), Microsoft.Extensions.Logging.Abstractions.NullLogger<MLMConquerorGlobalEdition.SignupAPI.Jobs.BuilderBonusSweepJob>.Instance,
            new Calificacion("AMB-MID"));
        await barrido.ExecuteAsync();

        var pagos = PorBeneficiario(db);
        pagos.Should().NotContainKey("AMB-MID");
        pagos["AMB-SPONSOR"].Should().Be(20m);
        pagos["AMB-TOP"].Should().Be(20m);
    }

    [Fact]
    public async Task En_el_barrido_un_alta_Turbo_paga_solo_las_filas_de_Turbo()
    {
        // Turbo es su propio producto: no se paga ademas el Sponsor ni el Builder de Elite.
        await using var db = await EscenarioAsync();
        db.OrderDetails.RemoveRange(db.OrderDetails);
        db.Products.Add(new Product
        {
            Id = "prod-turbo", Name = "Turbo", Description = "Turbo", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m,
            MembershipLevelId = 4, QualificationPoins = 6, IsActive = true, CreatedBy = "t",
        });
        db.OrderDetails.Add(new OrderDetail { OrderId = "order-1", ProductId = "prod-turbo", Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
        db.CommissionTypes.AddRange(
            new CommissionType { Id = 2, Name = "Member Bonus - Elite", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true, LevelNo = 3, Amount = 40m, PaymentDelayDays = 4, CreatedBy = "t" },
            new CommissionType { Id = 3, Name = "Member Bonus - Turbo", CommissionCategoryId = 1, IsActive = true, IsSponsorBonus = true, LevelNo = 4, Amount = 45m, PaymentDelayDays = 4, CreatedBy = "t" },
            new CommissionType { Id = 67, Name = "Builder Bonus Turbo – Gold", CommissionCategoryId = 7, IsActive = true, IsSponsorBonus = true, LevelNo = 4, LifeTimeRank = 2, Amount = 25m, PaymentDelayDays = 4, CreatedBy = "t" });
        db.MemberProfiles.Add(new MLMConquerorGlobalEdition.Domain.Entities.Member.MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = "MBR-NEW", FirstName = "Nuevo", LastName = "Miembro",
            Country = "US", SponsorMemberId = "AMB-SPONSOR", CreatedBy = "t",
        });
        db.Orders.Add(new Orders
        {
            Id = "order-1", MemberId = "MBR-NEW", OrderNo = "O-1", TotalAmount = 99m,
            Status = OrderStatus.Completed,
            OrderDate = Ahora, CreationDate = Ahora.AddHours(-1), CreatedBy = "t",
        });
        await db.SaveChangesAsync();

        var barrido = new MLMConquerorGlobalEdition.SignupAPI.Jobs.BuilderBonusSweepJob(
            db, new Reloj(), Microsoft.Extensions.Logging.Abstractions.NullLogger<MLMConquerorGlobalEdition.SignupAPI.Jobs.BuilderBonusSweepJob>.Instance,
            new Calificacion());
        await barrido.ExecuteAsync();

        var tipos = db.CommissionEarnings.Select(e => e.CommissionTypeId).OrderBy(t => t).ToList();
        tipos.Should().Equal(new[] { 3, 67 }, "solo el Sponsor Bonus de Turbo y el Builder Turbo del Gold; nada de Elite (2, 47-50)");
    }

    private sealed class Reloj : MLMConquerorGlobalEdition.SharedKernel.Interfaces.IDateTimeProvider
    {
        public DateTime Now => Ahora;
        public DateTime UtcNow => Ahora;
    }

    /// <summary>Todos calificados salvo los indicados.</summary>
    internal sealed class Calificacion(params string[] noCalificados) : IQualificationService
    {
        public Task<bool> IsQualifiedAsync(string memberId, CancellationToken ct = default)
            => Task.FromResult(!noCalificados.Contains(memberId));

        public Task<IReadOnlyDictionary<string, bool>> AreQualifiedAsync(IReadOnlyCollection<string> memberIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, bool>>(memberIds.Distinct().ToDictionary(id => id, id => !noCalificados.Contains(id)));
    }
}
