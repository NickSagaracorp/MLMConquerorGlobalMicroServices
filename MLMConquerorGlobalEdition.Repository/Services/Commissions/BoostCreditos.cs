namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// A quien le cuenta cada alta del Boost Bonus y cuantas le cuentan con el tope por pierna (plan p. 8). Lo usan
/// el calculo del motor y la pantalla del Boost (BizCenter y admin), para que la pantalla diga lo mismo que paga
/// el motor.
/// </summary>
public static class BoostCreditos
{
    /// <summary>
    /// Los creditos de un alta subiendo por su camino del arbol de inscripcion (<paramref name="segmentos"/> de la
    /// raiz al alta, el alta al final). <paramref name="rangosDeNivel"/> es el rango de por vida que pide cada
    /// nivel, de menor a mayor.
    /// </summary>
    /// <remarks>
    /// 1. El primer ascendiente con rango para el nivel mas bajo sin llenar se lleva el alta en ese nivel y en
    ///    todos los que su rango cubre (un Platinum o superior cuenta para Gold y Platinum a la vez).
    /// 2. Si su rango solo cubre niveles bajos, se sigue subiendo por encima de el para los que faltan.
    /// Un alta le cuenta a lo mas a una persona por nivel.
    /// </remarks>
    public static List<(int Nivel, string UplineId, string PiernaId)> DeUnAlta(
        IReadOnlyList<string> segmentos, IReadOnlyList<int> rangosDeNivel, Func<string, int?> rangoDePorVida)
    {
        var creditos = new List<(int, string, string)>();
        var desde = segmentos.Count - 2; // el padre directo del alta
        var nivel = 0;                   // el siguiente nivel sin llenar

        while (nivel < rangosDeNivel.Count && desde >= 0)
        {
            var encontrado = -1;
            for (var i = desde; i >= 0; i--)
            {
                if (rangoDePorVida(segmentos[i]) is not { } rango || rango < rangosDeNivel[nivel]) continue;

                var alto = nivel;
                while (alto + 1 < rangosDeNivel.Count && rango >= rangosDeNivel[alto + 1]) alto++;
                for (var t = nivel; t <= alto; t++)
                    creditos.Add((t, segmentos[i], segmentos[i + 1]));

                nivel = alto + 1;
                encontrado = i;
                break;
            }
            if (encontrado < 0) break; // no hay nadie mas arriba con rango para este nivel
            desde = encontrado - 1;
        }
        return creditos;
    }

    /// <summary>
    /// Las altas que cuentan con el tope por pierna: floor(meta x tope) por pierna (Gold 6 x 0,5 = 3; Platinum
    /// 12 x 0,5 = 6). Con meta 0 cuentan todas.
    /// </summary>
    public static List<string> Contados(
        IEnumerable<(string AltaId, string PiernaId)> creditos, int meta, double topePorPierna)
    {
        if (meta == 0) return creditos.Select(c => c.AltaId).Distinct().ToList();
        var porPierna = (int)Math.Floor(meta * topePorPierna);
        return creditos
            .GroupBy(c => c.PiernaId)
            .SelectMany(g => g.Select(c => c.AltaId).Distinct().Take(porPierna))
            .ToList();
    }
}
