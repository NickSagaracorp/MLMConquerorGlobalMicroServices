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

    /// <summary>
    /// El rango que persigue quien califica <paramref name="actual"/>: el siguiente por encima; el mas bajo si no
    /// califica ninguno; el mismo si ya es el mas alto. Null si no hay rangos.
    /// </summary>
    public static RangoEvaluable? Persigue(RangoEvaluable? actual, IReadOnlyList<RangoEvaluable> rangos)
    {
        if (rangos.Count == 0) return null;
        if (actual is null) return rangos[^1];
        var i = -1;
        for (var k = 0; k < rangos.Count; k++)
            if (rangos[k].Id == actual.Id) { i = k; break; }
        return i switch { < 0 => rangos[^1], 0 => rangos[0], _ => rangos[i - 1] };
    }

    /// <summary>Lo que una pierna del Dual Team cuenta para <paramref name="req"/>: hasta su tope y su umbral.</summary>
    public static int AporteDePierna(RankRequirement req, int pierna)
    {
        if (req.TeamPoints <= 0) return 0;
        var tope = RankCaps.DualTeamLegCap(req);
        return Math.Min(tope > 0 ? Math.Min(pierna, tope) : pierna, req.TeamPoints);
    }

    /// <summary>Lo que una rama del Enrollment Team cuenta para <paramref name="req"/>: hasta su tope y su umbral.</summary>
    public static int AporteDeRama(RankRequirement req, int rama)
    {
        if (req.EnrollmentTeam <= 0) return 0;
        var tope = RankCaps.EnrollmentBranchCap(req);
        return Math.Min(tope > 0 ? Math.Min(rama, tope) : rama, req.EnrollmentTeam);
    }
}
