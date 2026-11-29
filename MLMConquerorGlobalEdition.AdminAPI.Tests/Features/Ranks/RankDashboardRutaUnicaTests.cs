using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.Features.RankRequirements.GetRankDashboard;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using Xunit;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Features.Ranks;

/// <summary>
/// GET api/v1/admin/rank-definitions/dashboard estaba en dos controladores (AmbiguousMatchException). Queda una sola
/// accion y devuelve la forma que lee /admin/config/ranks/dashboard (Stats y Rows).
/// </summary>
public class RankDashboardRutaUnicaTests
{
    [Fact]
    public void Solo_una_accion_responde_GET_rank_definitions_dashboard()
    {
        var acciones =
            from t in typeof(RankDefinitionsController).Assembly.GetTypes()
            where typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract
            let ruta = t.GetCustomAttribute<RouteAttribute>()?.Template
            where ruta == "api/v1/admin/rank-definitions"
            from m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            where m.GetCustomAttributes<HttpGetAttribute>().Any(a => a.Template == "dashboard")
            select $"{t.Name}.{m.Name}";

        acciones.Should().ContainSingle().Which.Should().Be($"{nameof(RankDefinitionsController)}.{nameof(RankDefinitionsController.GetDashboard)}");
    }

    [Fact]
    public async Task El_panel_cuenta_por_rango_vigente_y_los_sin_rango()
    {
        await using var db = InMemoryDbHelper.Create();
        db.RankDefinitions.AddRange(
            new RankDefinition { Id = 1, Name = "Silver", SortOrder = 1, Status = RankDefinitionStatus.Active, CreatedBy = "t" },
            new RankDefinition { Id = 2, Name = "Gold", SortOrder = 2, Status = RankDefinitionStatus.Active, CreatedBy = "t" });
        foreach (var id in new[] { "A", "B", "C" })
            db.MemberProfiles.Add(new MemberProfile
            {
                MemberId = id, FirstName = id, LastName = "T", Country = "US", MemberType = MemberType.Ambassador,
                Status = MemberAccountStatus.Active, CreatedBy = "t"
            });
        var dia = new DateTime(2026, 11, 1);
        db.MemberRankHistories.AddRange(
            new MemberRankHistory { MemberId = "A", RankDefinitionId = 1, AchievedAt = dia, CreatedBy = "t" },
            new MemberRankHistory { MemberId = "A", RankDefinitionId = 2, AchievedAt = dia.AddDays(1), CreatedBy = "t" },
            new MemberRankHistory { MemberId = "B", RankDefinitionId = 1, AchievedAt = dia, CreatedBy = "t" });
        await db.SaveChangesAsync();

        var r = await new GetRankDashboardHandler(db).Handle(new GetRankDashboardQuery(), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value!.Stats.TotalMembers.Should().Be(2);
        r.Value.Stats.UnrankedCount.Should().Be(1);
        r.Value.Stats.HighestRankName.Should().Be("Gold");
        r.Value.Rows.Select(x => (x.RankName, x.MemberCount, x.Percentage)).Should().Equal(("Silver", 1, 50m), ("Gold", 1, 50m));
    }
}
