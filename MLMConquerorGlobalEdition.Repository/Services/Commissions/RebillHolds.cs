using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Segundas mitades del Fast Start Bonus y del Boost Bonus (plan p. 4 y 8): "50 % al calificar y 50 % con
/// la recompra del mes siguiente, con 14 dias de gracia". La segunda mitad se reparte en partes iguales
/// entre los miembros que generaron el bono y cada parte espera la recompra de SU miembro: si uno no
/// recompra, se pierde solo su parte.
/// </summary>
public static class RebillHolds
{
    /// <summary>Dias de gracia del plan para la recompra.</summary>
    public const int GraceDays = 14;

    /// <summary>
    /// La recompra es la del mes siguiente al alta; la fecha limite suma la gracia y cubre el dia 14 completo
    /// (hasta las 23:59:59), sin importar la hora del alta.
    /// </summary>
    public static DateTime DeadlineFor(DateTime enrollDate) =>
        enrollDate.Date.AddMonths(1).AddDays(GraceDays + 1).AddSeconds(-1);

    /// <summary>
    /// Reparte <paramref name="amount"/> entre los miembros, en centavos: el ultimo se queda con el resto
    /// para que la suma sea exacta.
    /// </summary>
    public static IReadOnlyList<decimal> Split(decimal amount, int parts)
    {
        if (parts <= 0) return [];
        var each = Math.Floor(amount / parts * 100m) / 100m;
        var result = Enumerable.Repeat(each, parts).ToArray();
        result[^1] = amount - each * (parts - 1);
        return result;
    }

    /// <summary>
    /// Las partes retenidas de una segunda mitad: una por miembro, en <see cref="CommissionEarningStatus.OnHold"/>,
    /// con su fecha limite. Van sin SourceOrderId (el indice unico por pedido y tipo es de la primera mitad);
    /// el pedido de origen queda en las notas.
    /// </summary>
    public static List<CommissionEarning> Hold(
        string beneficiaryMemberId,
        int commissionTypeId,
        decimal secondHalf,
        IReadOnlyList<(string MemberId, DateTime EnrollDate)> sources,
        DateTime now,
        DateTime? periodDate,
        string createdBy,
        string? sourceOrderId = null)
    {
        var holds = new List<CommissionEarning>();
        if (secondHalf <= 0 || sources.Count == 0) return holds;

        var parts = Split(secondHalf, sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            if (parts[i] <= 0) continue;
            var deadline = DeadlineFor(sources[i].EnrollDate);
            holds.Add(new CommissionEarning
            {
                BeneficiaryMemberId = beneficiaryMemberId,
                SourceMemberId      = sources[i].MemberId,
                CommissionTypeId    = commissionTypeId,
                Amount              = parts[i],
                Status              = CommissionEarningStatus.OnHold,
                EarnedDate          = now,
                // Provisional: al liberarse se recalcula desde la fecha de la recompra.
                PaymentDate         = deadline,
                PeriodDate          = periodDate,
                RebillDeadline      = deadline,
                Notes               = $"rebill-50pct: espera la recompra de {sources[i].MemberId} hasta {deadline:yyyy-MM-dd}"
                                      + (sourceOrderId is null ? "" : $" (pedido {sourceOrderId})"),
                CreatedBy           = createdBy,
                CreationDate        = now,
                LastUpdateDate      = now
            });
        }
        return holds;
    }
}

/// <summary>Fechas de pago del plan que comparten varios bonos.</summary>
public static class CommissionPaymentDates
{
    /// <summary>
    /// Boost Bonus (plan p. 8): ganado del 1 al 15, se paga el 30 del mismo mes (el ultimo dia en febrero);
    /// ganado del 16 al 31, el 15 del mes siguiente.
    /// </summary>
    public static DateTime Boost(DateTime earnedDate)
    {
        if (earnedDate.Day <= 15)
            return new DateTime(earnedDate.Year, earnedDate.Month,
                Math.Min(30, DateTime.DaysInMonth(earnedDate.Year, earnedDate.Month)));
        var next = earnedDate.AddMonths(1);
        return new DateTime(next.Year, next.Month, 15);
    }
}
