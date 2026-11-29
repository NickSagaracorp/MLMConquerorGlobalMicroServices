using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <summary>Un rango activo con su primer requisito, listo para evaluar.</summary>
public sealed record RangoEvaluable(int Id, int SortOrder, string Name, RankRequirement Requirement);

/// <summary>
/// El rango ACTUAL de un ambassador (plan de compensacion, p. 9 y 16): el mas alto que califica con su foto de hoy.
/// Una sola regla para el residual nocturno, que paga con ella, y para la pantalla que muestra el dia en vivo.
/// </summary>
public static class RangoActual
{
    /// <summary>Los rangos activos (SortOrder &gt; 0) con requisito, del mas alto al mas bajo.</summary>
    public static async Task<List<RangoEvaluable>> RangosAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.RankDefinitions.AsNoTracking()
            .Where(r => r.Status == RankDefinitionStatus.Active && r.SortOrder > 0)
            .Select(r => new { r.Id, r.SortOrder, r.Name, Req = r.Requirements.OrderBy(q => q.LevelNo).FirstOrDefault() })
            .ToListAsync(ct))
        .Where(r => r.Req is not null)
        .OrderByDescending(r => r.SortOrder)
        .Select(r => new RangoEvaluable(r.Id, r.SortOrder, r.Name, r.Req!))
        .ToList();

    /// <summary>El mas alto de <paramref name="rangos"/> (ya ordenados) que califica la foto; null si ninguno.</summary>
    public static (RangoEvaluable Rango, RankQualificationResult Resultado)? Evaluar(
        RankQualificationInputs foto, IReadOnlyList<RangoEvaluable> rangos)
    {
        foreach (var r in rangos)
        {
            var resultado = RankQualificationService.Evaluate(foto, r.Requirement);
            if (resultado.Qualifies) return (r, resultado);
        }
        return null;
    }
}
