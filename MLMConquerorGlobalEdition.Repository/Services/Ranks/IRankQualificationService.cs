using MLMConquerorGlobalEdition.Domain.Entities.Rank;

namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <summary>
/// THE single authority for rank qualification. EvaluateRankHandler and
/// RankComputationService both delegate here — no qualification logic anywhere else.
/// </summary>
public interface IRankQualificationService
{
    /// <summary>The universal gate (§2.3): resolves PCP + sponsored count internally.</summary>
    Task<bool> MeetsUniversalGateAsync(string memberId, CancellationToken ct = default);

    /// <summary>Full qualification for one rank: universal gate + every RankRequirement axis.</summary>
    Task<RankQualificationResult> QualifiesForRankAsync(
        string memberId, RankRequirement requirement, CancellationToken ct = default);

    /// <summary>
    /// Batched form of <see cref="QualifiesForRankAsync"/>: loads the member's qualification
    /// inputs (gate, dual-team legs, enrollment branches, personal points, external members,
    /// sales volume) ONCE and evaluates every supplied requirement against the same snapshot.
    /// Returns each requirement paired with its qualification result, preserving the input order.
    /// Use this when evaluating a member against multiple ranks in one call (e.g., the rank
    /// evaluation sweep) to avoid N round-trips to the database.
    /// </summary>
    Task<IReadOnlyList<(RankRequirement Requirement, RankQualificationResult Result)>>
        QualifiesForAllRanksAsync(
            string memberId,
            IReadOnlyList<RankRequirement> requirements,
            CancellationToken ct = default);

    /// <summary>
    /// The member's qualification inputs, loaded once: the same snapshot the evaluation uses.
    /// For callers that explain a rank (what is missing, per leg) rather than evaluate it.
    /// </summary>
    Task<RankQualificationInputs> GetQualificationInputsAsync(string memberId, CancellationToken ct = default);

    /// <summary>
    /// The same inputs for many members at once, with set-based queries (in chunks). For daily jobs
    /// that evaluate every ambassador (Dual Team Residuals): a few queries per chunk instead of ~6 per
    /// member. Members missing from the tree or statistics get the same zeros the single-member load gives.
    /// </summary>
    Task<IReadOnlyDictionary<string, RankQualificationInputs>> GetQualificationInputsForManyAsync(
        IReadOnlyCollection<string> memberIds, CancellationToken ct = default);
}
