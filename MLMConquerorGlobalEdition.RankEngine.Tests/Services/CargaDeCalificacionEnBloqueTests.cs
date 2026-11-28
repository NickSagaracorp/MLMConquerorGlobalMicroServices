using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.RankEngine.Tests.Helpers;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Services;

/// <summary>
/// La carga en bloque (para los residuales diarios) tiene que dar exactamente la misma foto que la
/// carga de un miembro, que es la que usa la calificacion de rango. Si se separan, el residual pagaria
/// por un rango distinto del que el ambassador ve en su panel.
/// </summary>
public class CargaDeCalificacionEnBloqueTests
{
    private static readonly DateTime Ahora = new(2026, 11, 27);

    private static async Task<AppDbContext> EscenarioAsync()
    {
        var db = InMemoryDbHelper.Create();
        db.Products.AddRange(
            new Product { Id = "elite", Name = "Elite", Description = "E", ImageUrl = "", MonthlyFee = 99m, SetupFee = 0m, QualificationPoins = 6, IsActive = true, CreatedBy = "t" },
            new Product { Id = "vip", Name = "VIP", Description = "V", ImageUrl = "", MonthlyFee = 49m, SetupFee = 0m, QualificationPoins = 1, IsActive = true, CreatedBy = "t" });

        // A patrocina a B (Elite activo), C (VIP activo), D (Elite cancelado) y E (cliente externo, Elite activo).
        // B patrocina a F. A tiene su propia Elite activa. Z no tiene nada.
        void Perfil(string id, string? sponsor, MemberType tipo = MemberType.Ambassador) => db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = id, FirstName = id, LastName = "T", Country = "US",
            SponsorMemberId = sponsor, MemberType = tipo, CreatedBy = "t",
        });
        void Membresia(string id, string producto, MembershipStatus estado)
        {
            var pedido = $"o-{id}";
            db.Orders.Add(new Orders { Id = pedido, MemberId = id, TotalAmount = 99m, Status = OrderStatus.Completed, OrderDate = Ahora, CreatedBy = "t" });
            db.OrderDetails.Add(new OrderDetail { OrderId = pedido, ProductId = producto, Quantity = 1, UnitPrice = 99m, CreatedBy = "t" });
            db.MembershipSubscriptions.Add(new MembershipSubscription
            {
                MemberId = id, MembershipLevelId = producto == "elite" ? 3 : 2, SubscriptionStatus = estado,
                StartDate = Ahora, LastOrderId = pedido, CreatedBy = "t",
            });
        }
        Perfil("A", null); Perfil("B", "A"); Perfil("C", "A"); Perfil("D", "A"); Perfil("E", "A", MemberType.ExternalMember);
        Perfil("F", "B"); Perfil("Z", null);
        Membresia("A", "elite", MembershipStatus.Active);
        Membresia("B", "elite", MembershipStatus.Active);
        Membresia("C", "vip", MembershipStatus.Active);
        Membresia("D", "elite", MembershipStatus.Cancelled);
        Membresia("E", "elite", MembershipStatus.Active);
        Membresia("F", "elite", MembershipStatus.Active);

        db.GenealogyTree.AddRange(
            new GenealogyEntity { MemberId = "B", ParentMemberId = "A", HierarchyPath = "/A/B/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "C", ParentMemberId = "A", HierarchyPath = "/A/C/", Level = 1, CreatedBy = "t" },
            new GenealogyEntity { MemberId = "F", ParentMemberId = "B", HierarchyPath = "/A/B/F/", Level = 2, CreatedBy = "t" });
        db.MemberStatistics.AddRange(
            new MemberStatisticEntity { MemberId = "A", PersonalPoints = 6, EnrollmentPoints = 25 },
            new MemberStatisticEntity { MemberId = "B", PersonalPoints = 6, EnrollmentPoints = 12 },
            new MemberStatisticEntity { MemberId = "F", PersonalPoints = 6, EnrollmentPoints = 6 });
        db.DualTeamTree.Add(new DualTeamEntity { MemberId = "A", LeftLegPoints = 200, RightLegPoints = 90, CreatedBy = "t" });
        await db.SaveChangesAsync();
        return db;
    }

    /// <summary>Umbral 1: la carga lee las tablas completas; el default va por trozos.</summary>
    private static RankQualificationService Servicio(AppDbContext db, bool completa = false) =>
        new(db, new EnrollmentTeamPointsService(db), new PersonalCustomerPointsService(db))
        {
            FullScanThreshold = completa ? 1 : int.MaxValue,
        };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task La_carga_en_bloque_da_la_misma_foto_que_la_de_cada_miembro(bool completa)
    {
        await using var db = await EscenarioAsync();
        var servicio = Servicio(db, completa);
        var ids = new[] { "A", "B", "C", "F", "Z" };

        var enBloque = await servicio.GetQualificationInputsForManyAsync(ids);

        foreach (var id in ids)
        {
            var uno = await servicio.GetQualificationInputsAsync(id);
            var otro = enBloque[id];
            otro.Should().BeEquivalentTo(uno, o => o.WithoutStrictOrderingFor(x => x.EnrollmentBranches), $"miembro {id}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task La_foto_de_A_cuenta_lo_que_dice_el_plan(bool completa)
    {
        await using var db = await EscenarioAsync();
        var foto = (await Servicio(db, completa).GetQualificationInputsForManyAsync(["A"]))["A"];

        // PCP: su Elite (6) + B Elite (6) + C VIP (1) + E Elite (6); D esta cancelado y no suma.
        foto.PersonalCustomerPoints.Should().Be(19);
        foto.SponsoredMembersCount.Should().Be(4);
        foto.ExternalMembersCount.Should().Be(1);
        foto.MeetsGate.Should().BeTrue();
        foto.LeftLegPoints.Should().Be(200);
        foto.RightLegPoints.Should().Be(90);
        foto.EnrollmentBranches.Select(b => (b.ChildMemberId, b.BranchPoints))
            .Should().BeEquivalentTo(new[] { ("B", 12), ("C", 0) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pedir_muchos_no_pierde_a_nadie(bool completa)
    {
        await using var db = await EscenarioAsync();
        var ids = Enumerable.Range(0, 4_500).Select(i => $"X{i}").Append("A").ToList();

        var enBloque = await Servicio(db, completa).GetQualificationInputsForManyAsync(ids);

        enBloque.Should().HaveCount(4_501);
        enBloque["X4499"].PersonalCustomerPoints.Should().Be(0);
        enBloque["A"].PersonalCustomerPoints.Should().Be(19);
    }
}
