using MLMConquerorGlobalEdition.Domain.Entities.Rank;

namespace MLMConquerorGlobalEdition.Repository.Services.Ranks;

/// <summary>
/// Topes por pierna de un requisito de rango: cuantos puntos de una pierna cuentan y cuantos
/// puntos elegibles suma el miembro. Es la unica copia de esas cuentas: la usan la calificacion
/// (<see cref="RankQualificationService"/>) y quien explica lo que falta para un rango (el
/// asistente), para que lo que se explica sea exactamente lo que se evalua.
/// </summary>
public static class RankCaps
{
    /// <summary>
    /// Tope de una pierna del Dual Team: <c>MaxTeamPointsPerBranch × TeamPoints</c>, redondeado.
    /// 0 significa sin tope.
    /// </summary>
    public static int DualTeamLegCap(RankRequirement req)
        => req.TeamPoints > 0 && req.MaxTeamPointsPerBranch > 0
            ? (int)Math.Round(req.MaxTeamPointsPerBranch * req.TeamPoints)
            : 0;

    /// <summary>
    /// Tope de una rama del Enrollment Team: <c>MaxEnrollmentTeamPointsPerBranch × EnrollmentTeam</c>,
    /// redondeado. 0 significa sin tope.
    /// </summary>
    public static int EnrollmentBranchCap(RankRequirement req)
        => req.EnrollmentTeam > 0 && req.MaxEnrollmentTeamPointsPerBranch > 0
            ? (int)Math.Round(req.MaxEnrollmentTeamPointsPerBranch * req.EnrollmentTeam)
            : 0;

    /// <summary>Cada pierna hasta su tope y la suma hasta el umbral. 0 si el rango no pide Dual Team.</summary>
    public static int EligibleDualTeam(RankRequirement req, int leftLeg, int rightLeg)
    {
        if (req.TeamPoints <= 0)
            return 0;

        var cap = DualTeamLegCap(req);
        var summed = cap > 0
            ? Math.Min(leftLeg, cap) + Math.Min(rightLeg, cap)
            : leftLeg + rightLeg;

        return Math.Min(summed, req.TeamPoints);
    }

    /// <summary>
    /// Si pasar de las piernas (<paramref name="oldLeft"/>, <paramref name="oldRight"/>) a las nuevas hace cumplir el eje
    /// de Dual Team de algun requisito que antes no cumplia. Es lo que decide, al vaciar las piernas del binario, a quien
    /// encolar para evaluar su rango (LegPointMaintenance repite la misma cuenta en SQL).
    /// </summary>
    public static bool CrossesDualTeamThreshold(IEnumerable<RankRequirement> requirements,
        int oldLeft, int oldRight, int newLeft, int newRight)
        => requirements.Any(r => r.TeamPoints > 0
                                 && EligibleDualTeam(r, newLeft, newRight) >= r.TeamPoints
                                 && EligibleDualTeam(r, oldLeft, oldRight) < r.TeamPoints);

    /// <summary>Cada rama hasta su tope y la suma hasta el umbral. 0 si el rango no pide Enrollment Team.</summary>
    public static int EligibleEnrollmentTeam(RankRequirement req, IEnumerable<EnrollmentBranchPoints> branches)
    {
        if (req.EnrollmentTeam <= 0)
            return 0;

        var cap = EnrollmentBranchCap(req);
        var summed = cap > 0
            ? branches.Sum(b => Math.Min(b.BranchPoints, cap))
            : branches.Sum(b => b.BranchPoints);

        return Math.Min(summed, req.EnrollmentTeam);
    }
}
