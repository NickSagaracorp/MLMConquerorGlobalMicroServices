using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Que tipos de comision son el Daily Residual (DTR) y como se eligen, en un solo sitio: el calculo nocturno, la
/// consolidacion semanal (CommissionEngine) y la consolidacion al vuelo (Billing).
/// </summary>
/// <remarks>
/// Un tipo DTR es <c>ResidualBased</c>, no se paga en el alta y no es de Matching (<c>ResidualOverCommissionType = 0</c>):
/// el Matching tambien es <c>ResidualBased</c>, pero paga sobre otra comision. Cada DTR paga un rango
/// (<c>CurrentRank</c> = <c>RankDefinitions.SortOrder</c>).
/// </remarks>
public static class TiposDelResidual
{
    public const string ConfiguracionAmbigua = "AMBIGUOUS_RESIDUAL_TYPES";

    /// <summary>Los tipos DTR (activos o no).</summary>
    public static IQueryable<CommissionType> Dtr(IQueryable<CommissionType> tipos) =>
        tipos.Where(t => t.ResidualBased && !t.IsPaidOnSignup && t.ResidualOverCommissionType == 0);

    /// <summary>
    /// El tipo DTR activo de cada rango. Si dos tipos activos pagan el mismo rango no hay forma correcta de elegir: devuelve
    /// el mensaje del conflicto (con los Ids) y el mapa vacio.
    /// </summary>
    public static (Dictionary<int, CommissionType> PorRango, string? Conflicto) PorRango(IEnumerable<CommissionType> activos)
    {
        var grupos = activos.Where(t => t.CurrentRank > 0).GroupBy(t => t.CurrentRank).ToList();
        var repetidos = grupos.Where(g => g.Count() > 1).OrderBy(g => g.Key).ToList();
        if (repetidos.Count > 0)
            return (new Dictionary<int, CommissionType>(),
                "Two or more active daily residual commission types pay the same rank: "
                + string.Join("; ", repetidos.Select(g =>
                    $"CurrentRank {g.Key} -> types {string.Join(", ", g.OrderBy(t => t.Id).Select(t => t.Id))}"))
                + ". Deactivate one or change its CurrentRank.");
        return (grupos.ToDictionary(g => g.Key, g => g.Single()), null);
    }

    /// <summary>
    /// Si activar o guardar <paramref name="tipo"/> deja dos tipos DTR activos con el mismo rango, el mensaje; si no, null.
    /// </summary>
    public static async Task<string?> ConflictoAlGuardarAsync(AppDbContext db, CommissionType tipo, CancellationToken ct = default)
    {
        if (!tipo.IsActive || !tipo.ResidualBased || tipo.IsPaidOnSignup || tipo.ResidualOverCommissionType != 0
            || tipo.CurrentRank <= 0)
            return null;
        var otro = await Dtr(db.CommissionTypes.AsNoTracking())
            .Where(t => t.IsActive && t.CurrentRank == tipo.CurrentRank && t.Id != tipo.Id)
            .OrderBy(t => t.Id)
            .Select(t => (int?)t.Id)
            .FirstOrDefaultAsync(ct);
        return otro is null
            ? null
            : $"Commission type {otro} is already the active daily residual type for CurrentRank {tipo.CurrentRank}.";
    }

    /// <summary>
    /// El tipo con que se acredita la consolidacion del residual en <c>CommissionEarnings</c>: el DTR del rango mas bajo
    /// (hoy el 7, "DTR - Silver"), activo o no (lo que se consolida ya se gano, aunque hoy el residual este apagado), y a
    /// igualdad, el de menor Id. Antes era "el primer tipo residual activo por Id" (podia ser uno de Matching) y, sin
    /// ninguno activo, el Id 1, que es otra comision. Sin ningun DTR, falla con un mensaje claro.
    /// </summary>
    public static async Task<int> TipoDeConsolidacionAsync(AppDbContext db, CancellationToken ct = default)
    {
        var id = await TipoDeConsolidacionONullAsync(db, ct);
        return id ?? throw new InvalidOperationException(
            "No daily residual commission type exists (ResidualBased, not paid on signup, not Matching): " +
            "the consolidated residual cannot be credited.");
    }

    /// <summary>La misma eleccion que <see cref="TipoDeConsolidacionAsync"/>; null si no hay ningun DTR.</summary>
    public static Task<int?> TipoDeConsolidacionONullAsync(AppDbContext db, CancellationToken ct = default) =>
        Dtr(db.CommissionTypes.AsNoTracking())
            .OrderByDescending(t => t.CurrentRank > 0)
            .ThenBy(t => t.CurrentRank)
            .ThenBy(t => t.Id)
            .Select(t => (int?)t.Id)
            .FirstOrDefaultAsync(ct);
}
