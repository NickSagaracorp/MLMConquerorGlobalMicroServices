using MLMConquerorGlobalEdition.Domain.Entities.Membership;

namespace MLMConquerorGlobalEdition.Repository.Queries;

/// <summary>
/// Las suscripciones que estaban activas en un momento del pasado, para calcular o consultar un mes o una semana
/// que ya paso con los datos de entonces y no con los de hoy.
/// </summary>
/// <remarks>
/// COMO SE SABE EL ESTADO DE ENTONCES. El estado de hoy, deshaciendo los cambios posteriores al corte: si la
/// suscripcion cambio de estado despues del corte, el estado que tenia es el <c>OldStatus</c> del primero de esos
/// cambios (null = todavia no existia); si no cambio, es el de hoy. Solo se leen los cambios posteriores al corte,
/// pocos para un periodo reciente. MembershipStatusHistories la escribe StatusHistoryInterceptor en cada alta y
/// cambio de estado guardado por EF.
///
/// QUE ADEMAS HABIA EMPEZADO: <c>StartDate</c> antes del corte. Cada cambio de nivel es otra suscripcion, asi que
/// el nivel de una fila no cambia.
///
/// EL CORTE ES EXCLUSIVO: el estado "al corte" es el que quedo despues de todo lo ocurrido antes del corte. Para un
/// mes, el corte es el dia 1 del mes siguiente; para una semana, el lunes siguiente.
/// </remarks>
public static class SuscripcionesAlCorte
{
    public static IQueryable<MembershipSubscription> ActivasAl(
        this IQueryable<MembershipSubscription> suscripciones,
        IQueryable<MembershipStatusHistory> historial,
        DateTime corte)
        => suscripciones.Where(s => !s.IsDeleted && s.StartDate < corte
            && (historial
                    .Where(h => h.MemberId == s.MemberId && h.SubscriptionId == s.Id && h.ChangedAt >= corte
                             && h.OldStatus != null)
                    .OrderBy(h => h.ChangedAt).ThenBy(h => h.Id)
                    .Select(h => (int?)h.OldStatus)
                    .FirstOrDefault()
                ?? (int)s.SubscriptionStatus) == (int)MembershipStatus.Active);
}
