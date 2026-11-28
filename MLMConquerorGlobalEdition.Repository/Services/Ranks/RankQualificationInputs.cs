namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <summary>
/// Todo lo que lee la calificacion de rango de un miembro, en una sola foto: la puerta universal
/// (con sus umbrales), las dos piernas del Dual Team, las ramas del Enrollment Team y el resto de
/// ejes. Publica para que quien explica un rango parta de los mismos numeros que quien lo evalua.
/// </summary>
public sealed record RankQualificationInputs(
    bool MeetsGate,
    int PersonalCustomerPoints,
    int SponsoredMembersCount,
    int GateMinSponsoredMembers,
    int GateMinPersonalPointsWithSponsors,
    int GateMinPersonalPointsWithoutSponsors,
    int LeftLegPoints,
    int RightLegPoints,
    IReadOnlyList<EnrollmentBranchPoints> EnrollmentBranches,
    int PersonalPoints,
    int ExternalMembersCount,
    decimal SalesVolume);
