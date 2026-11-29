namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <summary>
/// Evalua el rango de un miembro y lo asciende si califica. Lo implementa RankEngine (EvaluateRankHandler por MediatR);
/// vive aqui para que los jobs recurrentes de rango (<c>ProcessRankQueueJob</c>, <c>RankEvaluationSweepJob</c>) esten en
/// Repository, el ensamblado que todos los servidores de Hangfire pueden cargar.
/// </summary>
public interface IEvaluadorDeRango
{
    /// <summary>
    /// True si el miembro subio de rango. Un resultado de negocio sin ascenso (no califica, no existe) es false; un error
    /// inesperado se propaga para que quien llama lo anote y lo reintente.
    /// </summary>
    Task<bool> EvaluarAsync(string memberId, CancellationToken ct = default);
}
