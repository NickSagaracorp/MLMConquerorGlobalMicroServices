using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Queries;

/// <summary>
/// El camino del arbol de inscripcion (HierarchyPath) del nodo VIGENTE de varios miembros a la vez: el mas
/// reciente por CreationDate, con desempate por Id, la misma eleccion que <see cref="GenealogySubtree.CurrentOfAsync"/>
/// para uno. Un ToDictionary por MemberId sobre todas las filas fallaba si un miembro tenia dos nodos vivos y,
/// con un FirstOrDefault sin orden, podia tomar el obsoleto.
/// </summary>
/// <remarks>
/// Lo usan los calculos por lote que suben por la linea de inscripcion: el Boost (motor y pantalla) y el barrido
/// del Builder Bonus.
/// </remarks>
public static class CaminosVigentes
{
    /// <summary>MemberId → HierarchyPath de su nodo vigente. Quien no esta en el arbol no aparece.</summary>
    public static async Task<Dictionary<string, string>> DeAsync(
        AppDbContext db, IReadOnlyCollection<string> memberIds, CancellationToken ct = default)
    {
        var ids = memberIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);

        var arbol = db.GenealogyTree.AsNoTracking();
        var filas = await arbol
            .Where(g => ids.Contains(g.MemberId)
                     && !arbol.Any(o => o.MemberId == g.MemberId
                                     && (o.CreationDate > g.CreationDate
                                         || (o.CreationDate == g.CreationDate && string.Compare(o.Id, g.Id) > 0))))
            .Select(g => new { g.MemberId, g.HierarchyPath })
            .ToListAsync(ct);

        return filas
            .GroupBy(f => f.MemberId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().HierarchyPath, StringComparer.Ordinal);
    }

    /// <summary>El camino del nodo vigente de un miembro; null si no esta en el arbol.</summary>
    public static async Task<string?> DeAsync(AppDbContext db, string memberId, CancellationToken ct = default) =>
        (await db.GenealogyTree.AsNoTracking().CurrentOfAsync(memberId, ct))?.HierarchyPath;

    /// <summary>Los segmentos del camino, de la raiz al propio miembro.</summary>
    public static string[] Segmentos(string? camino) =>
        string.IsNullOrEmpty(camino) ? [] : camino.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Los ascendientes del camino, del mas cercano a la raiz (sin el propio miembro).</summary>
    public static List<string> Ascendientes(string? camino) =>
        Segmentos(camino).SkipLast(1).Reverse().ToList();
}
