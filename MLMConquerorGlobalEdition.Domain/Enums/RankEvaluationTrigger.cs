namespace MLMConquerorGlobalEdition.Domain.Enums;

public enum RankEvaluationTrigger
{
    Enrollment       = 1,
    Placement        = 2,
    MembershipChange = 3,
    /// <summary>El vaciado de piernas del binario hizo cruzar a un miembro el umbral de Dual Team de algun rango.</summary>
    LegPoints        = 4
}
