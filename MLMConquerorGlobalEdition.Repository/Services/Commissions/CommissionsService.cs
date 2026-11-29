using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <inheritdoc />
public class CommissionsService : ICommissionsService
{
    // Category IDs — mirror BizCenter handler constants.
    private const int FastStartBonusCategoryId    = 2;
    private const int DualTeamResidualCategoryId  = 3;
    private const int PresidentialBonusCategoryId = 4;
    private const int BoostBonusCategoryId        = 4;
    private const int CarBonusCategoryId          = 4; // BizCenter handler uses 4 + name "Car"
    private const int CarBonusTypeId              = 85;

    // Comp plan: Elite=6 pts, Turbo=6 pts, VIP=1 pt per active subscription.
    private static readonly Dictionary<int, int> LevelPoints = new() { [2] = 1, [3] = 6, [4] = 6 };

    private readonly AppDbContext      _db;
    private readonly IDateTimeProvider _clock;

    /// <param name="clock">Hora de Nueva York: el "ahora" de todo el servicio sale de aquí.</param>
    public CommissionsService(AppDbContext db, IDateTimeProvider clock)
    {
        _db    = db;
        _clock = clock;
    }

    // ─── Summary ───────────────────────────────────────────────────────────
    public async Task<CommissionSummaryView> GetSummaryAsync(
        string memberId, CancellationToken ct = default)
    {
        var currentYear = _clock.Now.Year;

        var earnings = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId)
            .Select(c => new { c.Amount, c.Status, c.EarnedDate })
            .ToListAsync(ct);

        return new CommissionSummaryView
        {
            PendingTotal     = earnings.Where(c => c.Status == CommissionEarningStatus.Pending).Sum(c => c.Amount),
            PaidTotal        = earnings.Where(c => c.Status == CommissionEarningStatus.Paid).Sum(c => c.Amount),
            CurrentYearTotal = earnings.Where(c => c.Status == CommissionEarningStatus.Paid && c.EarnedDate.Year == currentYear).Sum(c => c.Amount)
        };
    }

    // ─── Commissions list ──────────────────────────────────────────────────
    public async Task<PagedResult<CommissionEarningView>> GetCommissionsAsync(
        string memberId, int page, int pageSize,
        string? status, DateTime? from, DateTime? to,
        CancellationToken ct = default)
    {
        CommissionEarningStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status)
            && Enum.TryParse<CommissionEarningStatus>(status, ignoreCase: true, out var parsed))
        {
            statusFilter = parsed;
        }

        var baseQuery = _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId)
            .Where(c => statusFilter == null || c.Status == statusFilter.Value)
            .Where(c => from == null || c.EarnedDate >= from.Value)
            .Where(c => to   == null || c.EarnedDate <= to.Value);

        // Rows are GROUPED, and both the page count and the "Showing X of Y" total are over
        // GROUPS — never the raw earnings. A single payment run sums thousands of individual
        // earnings; paginating the raw rows produced thousands of pages all showing the same
        // group. Pending groups by (EarnedDate, PaymentDate); Paid (and any other status) by
        // PaymentDate only. The detail popup (GetBreakdownAsync) drills into the individual
        // earnings for the clicked group on demand.
        var groupByEarned = string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase);
        var statusText    = statusFilter?.ToString() ?? status ?? string.Empty;

        IQueryable<CommissionEarningView> grouped = groupByEarned
            ? baseQuery
                .GroupBy(c => new { Earned = c.EarnedDate.Date, Payment = c.PaymentDate.Date })
                .Select(g => new CommissionEarningView
                {
                    EarnedDate  = g.Key.Earned,
                    PaymentDate = g.Key.Payment,
                    Amount      = g.Sum(x => x.Amount),
                    Status      = statusText
                })
            : baseQuery
                .GroupBy(c => c.PaymentDate.Date)
                .Select(g => new CommissionEarningView
                {
                    EarnedDate  = g.Key, // Paid view ignores earned date (grouped by payment only)
                    PaymentDate = g.Key,
                    Amount      = g.Sum(x => x.Amount),
                    Status      = statusText
                });

        var totalCount = await grouped.CountAsync(ct);

        var items = await grouped
            .OrderByDescending(v => v.PaymentDate)
            .ThenByDescending(v => v.EarnedDate)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<CommissionEarningView>
        {
            Items      = items,
            TotalCount = totalCount,
            Page       = page,
            PageSize   = pageSize
        };
    }

    // ─── History ───────────────────────────────────────────────────────────
    public async Task<List<CommissionHistoryYearView>> GetHistoryAsync(
        string memberId, CancellationToken ct = default)
    {
        var grouped = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId && c.Status == CommissionEarningStatus.Paid)
            .GroupBy(c => new { c.EarnedDate.Year, c.EarnedDate.Month })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                Total = g.Sum(c => c.Amount)
            })
            .OrderByDescending(g => g.Year)
            .ThenByDescending(g => g.Month)
            .ToListAsync(ct);

        return grouped
            .GroupBy(g => g.Year)
            .Select(yg => new CommissionHistoryYearView
            {
                Year        = yg.Key,
                TotalIncome = yg.Sum(m => m.Total),
                Months      = yg
                    .OrderByDescending(m => m.Month)
                    .Select(m => new CommissionHistoryMonthView
                    {
                        MonthNo     = m.Month,
                        MonthName   = new DateTime(m.Year, m.Month, 1).ToString("MMMM"),
                        TotalIncome = m.Total
                    })
                    .ToList()
            })
            .ToList();
    }

    // ─── Breakdown ─────────────────────────────────────────────────────────
    public async Task<List<CommissionBreakdownView>> GetBreakdownAsync(
        string memberId, DateTime paymentDate, DateTime? earnedDate,
        CancellationToken ct = default)
    {
        var targetDateUtc = paymentDate.Date;

        var raw = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId
                     && c.PaymentDate.Date == targetDateUtc
                     && (earnedDate == null || c.EarnedDate.Date == earnedDate.Value.Date))
            .Join(
                _db.CommissionTypes,
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, ct2) => new
                {
                    c.SourceMemberId,
                    c.SourceOrderId,
                    c.Notes,
                    c.Amount,
                    TypeName = ct2.Name,
                    TypeDesc = ct2.Description
                })
            .OrderBy(d => d.TypeName)
            .ToListAsync(ct);

        var sourceOrderIds = raw
            .Where(x => x.SourceOrderId != null)
            .Select(x => x.SourceOrderId!)
            .Distinct()
            .ToList();

        var orderNumbers = sourceOrderIds.Count > 0
            ? await _db.Orders
                .AsNoTracking()
                .Where(o => sourceOrderIds.Contains(o.Id))
                .Select(o => new { o.Id, Display = o.OrderNo ?? o.Id })
                .ToDictionaryAsync(o => o.Id, o => o.Display, ct)
            : new Dictionary<string, string>();

        var sourceIds = raw
            .Where(x => x.SourceMemberId != null)
            .Select(x => x.SourceMemberId!)
            .Distinct()
            .ToList();

        var memberNames = sourceIds.Count > 0
            ? await _db.MemberProfiles
                .AsNoTracking()
                .Where(mp => sourceIds.Contains(mp.MemberId))
                .Select(mp => new { mp.MemberId, FullName = mp.FirstName + " " + mp.LastName })
                .ToDictionaryAsync(mp => mp.MemberId, mp => mp.FullName, ct)
            : new Dictionary<string, string>();

        return raw.Select(x =>
        {
            string detail;
            if (!string.IsNullOrWhiteSpace(x.Notes))
            {
                // Notes stores human-readable detail (e.g. FSB "Member1 — Member2" format)
                detail = x.Notes;
            }
            else if (x.SourceOrderId != null)
            {
                var orderRef = orderNumbers.TryGetValue(x.SourceOrderId, out var no) ? no : x.SourceOrderId;
                var name = x.SourceMemberId != null && memberNames.TryGetValue(x.SourceMemberId, out var fullName)
                    ? $"{fullName} ({x.SourceMemberId})"
                    : x.SourceMemberId ?? string.Empty;
                detail = $"Order #{orderRef} — {name}";
            }
            else
            {
                detail = x.TypeDesc ?? string.Empty;
            }
            return new CommissionBreakdownView
            {
                CommissionTypeName = x.TypeName,
                Detail             = detail,
                Amount             = x.Amount
            };
        }).ToList();
    }

    // ─── Month breakdown ───────────────────────────────────────────────────
    public async Task<List<CommissionMonthBreakdownView>> GetMonthBreakdownAsync(
        string memberId, int year, int month,
        CancellationToken ct = default)
    {
        var raw = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId
                     && c.EarnedDate.Year  == year
                     && c.EarnedDate.Month == month)
            .Join(
                _db.CommissionTypes,
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, ct2) => new
                {
                    TypeName    = ct2.Name,
                    Description = ct2.Description ?? string.Empty,
                    c.EarnedDate,
                    c.PaymentDate,
                    c.Amount,
                    Status      = c.Status.ToString()
                })
            .OrderBy(x => x.TypeName)
            .ThenByDescending(x => x.EarnedDate)
            .ToListAsync(ct);

        return raw
            .GroupBy(x => x.TypeName)
            .Select(g => new CommissionMonthBreakdownView
            {
                CommissionTypeName = g.Key,
                Items = g.Select(i => new CommissionMonthItemView
                {
                    EarnedDate  = i.EarnedDate,
                    PaymentDate = i.PaymentDate,
                    Detail      = i.Description,
                    Amount      = i.Amount,
                    Status      = i.Status
                }).ToList()
            })
            .ToList();
    }

    // ─── Dual residual ─────────────────────────────────────────────────────
    public Task<PagedResult<CommissionEarningView>> GetDualResidualAsync(
        string memberId, int page, int pageSize,
        int? year = null, int? month = null, CancellationToken ct = default)
        => GetCategoryPagedAsync(memberId, page, pageSize,
            categoryId: DualTeamResidualCategoryId, nameContains: null,
            includeDescription: false, year: year, month: month, ct: ct);

    public async Task<List<MonthlyAmountView>> GetDualResidualChartAsync(
        string memberId, int months, CancellationToken ct = default)
    {
        if (months <= 0) months = 6;
        months = Math.Min(months, 24);

        // El gráfico lee DailyResidualEarnings, que es lo que escribe el motor de residuales.
        // CommissionEarnings de la categoría 3 mezcla débitos negativos y consolidaciones.
        // Ancla en el día 1 del mes en curso según la hora de Nueva York; la ventana va hacia atrás
        // para que el último punto sea siempre el mes en curso, aunque no haya actividad.
        var now       = _clock.Now;
        var anchor    = new DateTime(now.Year, now.Month, 1);
        var rangeFrom = anchor.AddMonths(-(months - 1));
        var rangeTo   = anchor.AddMonths(1);    // exclusive upper bound

        var raw = await _db.DailyResidualEarnings.AsNoTracking()
            .Where(e => e.BeneficiaryMemberId == memberId
                     && e.Status              != CommissionEarningStatus.Cancelled
                     && e.EarnedDate          >= rangeFrom
                     && e.EarnedDate          <  rangeTo)
            .GroupBy(e => new { e.EarnedDate.Year, e.EarnedDate.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Amount = g.Sum(e => e.Amount) })
            .ToListAsync(ct);

        var bucketed = raw.ToDictionary(r => (r.Year, r.Month), r => r.Amount);

        var series = new List<MonthlyAmountView>(months);
        for (var i = 0; i < months; i++)
        {
            var d = rangeFrom.AddMonths(i);
            bucketed.TryGetValue((d.Year, d.Month), out var amt);
            series.Add(new MonthlyAmountView { Year = d.Year, Month = d.Month, Amount = amt });
        }
        return series;
    }

    // ─── Fast Start Bonus list ─────────────────────────────────────────────
    public Task<PagedResult<CommissionEarningView>> GetFastStartBonusAsync(
        string memberId, int page, int pageSize, CancellationToken ct = default)
        => GetCategoryPagedAsync(memberId, page, pageSize,
            categoryId: FastStartBonusCategoryId, nameContains: null,
            includeDescription: true, ct: ct);

    // ─── Fast Start Bonus summary (windows) ────────────────────────────────
    public async Task<CommissionBonusSummaryView> GetFastStartBonusSummaryAsync(
        string memberId, CancellationToken ct = default)
    {
        var now = _clock.Now;

        // 1. Eligible sponsored member IDs (only active Elite / Turbo memberships count)
        var eligibleMemberIds = await _db.MembershipSubscriptions
            .AsNoTracking()
            .Where(s => s.SubscriptionStatus == MembershipStatus.Active)
            .Join(
                _db.MembershipLevels.Where(l => l.Name.Contains("Elite") || l.Name.Contains("Turbo")),
                s => s.MembershipLevelId,
                l => l.Id,
                (s, _) => s.MemberId)
            .ToHashSetAsync(ct);

        // Enroll dates of directly-sponsored members with eligible membership
        var sponsoredEnrollments = await _db.MemberProfiles
            .AsNoTracking()
            .Where(m => m.SponsorMemberId == memberId && eligibleMemberIds.Contains(m.MemberId))
            .Select(m => m.EnrollDate)
            .ToListAsync(ct);

        // 2. FSB earnings (all non-cancelled) — carry EarnedDate to compute dynamic windows
        var fsbEarnings = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId && c.Status != CommissionEarningStatus.Cancelled)
            .Join(
                _db.CommissionTypes.Where(t => t.CommissionCategoryId == FastStartBonusCategoryId),
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, ct2) => new { ct2.TriggerOrder, c.EarnedDate, c.Amount })
            .ToListAsync(ct);

        var totalCount  = fsbEarnings.Count;
        var totalAmount = fsbEarnings.Sum(x => x.Amount);

        // Earliest earn date & total amount per TriggerOrder
        var earnByOrder = fsbEarnings
            .GroupBy(x => x.TriggerOrder)
            .ToDictionary(g => g.Key, g => (
                EarnedDate: g.Min(x => x.EarnedDate),
                Amount:     g.Sum(x => x.Amount)));

        // 3. Countdown record (keyed by UserId, not MemberId string)
        var memberUserId = await _db.MemberProfiles
            .AsNoTracking()
            .Where(m => m.MemberId == memberId)
            .Select(m => m.UserId)
            .FirstOrDefaultAsync(ct);

        var countdown = memberUserId != default
            ? await _db.CommissionCountDowns
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.MemberId == memberUserId, ct)
            : null;

        if (countdown is null)
            return new CommissionBonusSummaryView
            {
                Count       = totalCount,
                TotalAmount = totalAmount
            };

        // 4. FSB1 normal earned = TriggerOrder 1 commission earned before W1 normal end
        var w1NormalEnd = countdown.FastStartBonus1End;
        var w1ExtEnd    = countdown.FastStartBonus1ExtendedEnd;

        earnByOrder.TryGetValue(1, out var fsb1Earn);
        var fsb1NormalEarned   = fsb1Earn != default && fsb1Earn.EarnedDate <= w1NormalEnd;
        // Decision de Nick: la ventana 1 ganada en la extendida pierde las 2 y 3. Misma funcion que el motor.
        var fsb1ExtendedEarned = fsb1Earn != default
            && FastStartReglas.Ventana1GanadaEnExtendida(w1NormalEnd, w1ExtEnd, fsb1Earn.EarnedDate);

        earnByOrder.TryGetValue(2, out var fsb2Earn);
        earnByOrder.TryGetValue(3, out var fsb3Earn);

        // 5. Dynamic W2/W3 dates — FSB2 starts the moment FSB1 was earned (if earned early)
        var w2Start = fsb1NormalEarned
            ? fsb1Earn.EarnedDate
            : countdown.FastStartBonus2Start;
        var w2End   = fsb1NormalEarned
            ? fsb1Earn.EarnedDate.AddDays(7)
            : countdown.FastStartBonus2End;

        var w3Start = fsb2Earn != default
            ? fsb2Earn.EarnedDate
            : countdown.FastStartBonus3Start;
        var w3End   = fsb2Earn != default
            ? fsb2Earn.EarnedDate.AddDays(7)
            : countdown.FastStartBonus3End;

        // 6. Mode flags
        var isExtendedMode     = now > w1NormalEnd && !fsb1NormalEarned;
        var isDisqualifiedW2W3 = fsb1ExtendedEarned;

        // 7. Build windows
        FsbWindowView BuildWindow(int num, bool isPromo, DateTime start, DateTime end, decimal amount, bool hidden)
        {
            var isCompleted    = amount > 0;  // earned = completed regardless of whether window has closed
            var isExpired      = !isCompleted && now > end;
            var isActive       = !isCompleted && !isExpired && now >= start;
            var sponsoredCount = sponsoredEnrollments.Count(d => d >= start && d <= end);
            return new FsbWindowView
            {
                WindowNumber   = num,
                IsPromo        = isPromo,
                Amount         = amount,
                IsCompleted    = isCompleted,
                IsActive       = isActive,
                StartDate      = start,
                EndDate        = end,
                SponsoredCount = sponsoredCount,
                IsHidden       = hidden
            };
        }

        var w1NormalStart = countdown.FastStartBonus1Start;
        var w1ExtStart    = countdown.FastStartBonus1ExtendedStart;

        var windows = new List<FsbWindowView>
        {
            // Normal W1
            BuildWindow(1, false, w1NormalStart, w1NormalEnd,
                fsb1NormalEarned ? fsb1Earn.Amount : 0m,
                hidden: false),

            // Normal W2 — hidden when in extended mode or disqualified
            BuildWindow(2, false, w2Start, w2End,
                fsb2Earn != default ? fsb2Earn.Amount : 0m,
                hidden: isExtendedMode || isDisqualifiedW2W3),

            // Normal W3 — hidden when in extended mode or disqualified
            BuildWindow(3, false, w3Start, w3End,
                fsb3Earn != default ? fsb3Earn.Amount : 0m,
                hidden: isExtendedMode || isDisqualifiedW2W3),

            // Extended W1 (Promo)
            BuildWindow(1, true, w1ExtStart, w1ExtEnd,
                fsb1ExtendedEarned ? fsb1Earn.Amount : 0m,
                hidden: false),
        };

        return new CommissionBonusSummaryView
        {
            Count              = totalCount,
            TotalAmount        = totalAmount,
            Windows            = windows,
            IsExtendedMode     = isExtendedMode,
            IsDisqualifiedW2W3 = isDisqualifiedW2W3
        };
    }

    // ─── Presidential bonus list ──────────────────────────────────────────
    public Task<PagedResult<CommissionEarningView>> GetPresidentialBonusAsync(
        string memberId, int page, int pageSize, CancellationToken ct = default)
        => GetCategoryPagedAsync(memberId, page, pageSize,
            categoryId: PresidentialBonusCategoryId, nameContains: "Presidential",
            includeDescription: false, ct: ct);

    // ─── Presidential bonus summary ────────────────────────────────────────
    public async Task<CommissionBonusSummaryView> GetPresidentialBonusSummaryAsync(
        string memberId, CancellationToken ct = default)
    {
        var summary = await _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId)
            .Join(
                _db.CommissionTypes.Where(t => t.CommissionCategoryId == PresidentialBonusCategoryId
                                            && t.Name.Contains("Presidential")),
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, _) => c.Amount)
            .GroupBy(_ => 1)
            .Select(g => new CommissionBonusSummaryView
            {
                Count       = g.Count(),
                TotalAmount = g.Sum()
            })
            .FirstOrDefaultAsync(ct);

        return summary ?? new CommissionBonusSummaryView();
    }

    // ─── Boost bonus list ─────────────────────────────────────────────────
    public Task<PagedResult<CommissionEarningView>> GetBoostBonusAsync(
        string memberId, int page, int pageSize, CancellationToken ct = default)
        => GetCategoryPagedAsync(memberId, page, pageSize,
            categoryId: BoostBonusCategoryId, nameContains: "Boost",
            includeDescription: false, ct: ct);

    // ─── Boost bonus member summary ────────────────────────────────────────
    public async Task<BoostBonusMemberSummaryView> GetBoostBonusMemberSummaryAsync(
        string memberId, CancellationToken ct = default)
    {
        // Downline member IDs from enrollment tree (direct and indirect), by the member's current Node
        var me = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(memberId, ct);
        if (me is null)
            return new BoostBonusMemberSummaryView();

        var downlineMemberIds = await _db.GenealogyTree
            .AsNoTracking()
            .CurrentUnder(me)
            .Where(g => g.MemberId != memberId)
            .Select(g => g.MemberId)
            .ToListAsync(ct);

        if (downlineMemberIds.Count == 0)
            return new BoostBonusMemberSummaryView();

        // Latest subscription per downline member
        var subscriptions = await _db.MembershipSubscriptions
            .AsNoTracking()
            .Where(s => downlineMemberIds.Contains(s.MemberId) && !s.IsDeleted)
            .GroupBy(s => s.MemberId)
            .Select(g => g.OrderByDescending(s => s.CreationDate).First())
            .ToListAsync(ct);

        var total    = subscriptions.Count;
        var active   = subscriptions.Count(s => s.SubscriptionStatus == MembershipStatus.Active);
        var inactive = total - active;

        return new BoostBonusMemberSummaryView
        {
            TotalMembers      = total,
            ActiveRebilling   = active,
            InactiveRebilling = inactive
        };
    }

    // ─── Periodos del Boost (semana) y del Car (mes) ────────────────────────
    // Se puede ver cualquier semana o mes desde el alta del miembro, con los datos de entonces: las suscripciones
    // activas al cierre (SuscripcionesAlCorte) y el rango de por vida alcanzado antes del cierre. Con la misma regla
    // que el motor (BoostCreditos), para que la pantalla diga lo mismo que se paga.

    private static DateTime LunesDe(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    private static DateTime PrimeroDe(DateTime d) => new(d.Year, d.Month, 1);

    private async Task<DateTime?> AltaDeAsync(string memberId, CancellationToken ct) =>
        await _db.MemberProfiles.AsNoTracking()
            .Where(m => m.MemberId == memberId)
            .Select(m => (DateTime?)m.EnrollDate)
            .FirstOrDefaultAsync(ct);

    private sealed record AltaBoost(string MemberId, string HierarchyPath, int Points);

    private sealed record SemanaBoost(
        DateTime Inicio,
        HierarchyId? Nodo,
        List<CommissionType> Tipos,
        List<AltaBoost> Altas,
        List<HashSet<string>> ContadosPorNivel,
        int? MiRango);

    /// <summary>
    /// Las altas Elite/Turbo de la semana en el equipo del miembro (misma regla que el motor: alta en la semana y
    /// un pedido completado de un producto Elite o Turbo) y las que le cuentan en cada nivel del Boost.
    /// </summary>
    private async Task<SemanaBoost> SemanaBoostAsync(string memberId, DateTime? semana, CancellationToken ct)
    {
        var inicio = LunesDe(semana ?? _clock.Now);
        var fin    = inicio.AddDays(7);

        var tipos = await _db.CommissionTypes.AsNoTracking()
            .Where(t => t.IsActive && !t.IsPaidOnSignup && !t.ResidualBased && !t.IsSponsorBonus && t.TriggerOrder > 0)
            .OrderBy(t => t.LifeTimeRank).ThenBy(t => t.NewMembers)
            .ToListAsync(ct);

        var me = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(memberId, ct);
        if (me is null || tipos.Count == 0)
            return new SemanaBoost(inicio, me, tipos, [], tipos.Select(_ => new HashSet<string>()).ToList(), null);

        int[] niveles = [3, 4];
        var altas = await (
            from mp in _db.MemberProfiles.AsNoTracking()
            join g  in _db.GenealogyTree.AsNoTracking().CurrentUnder(me) on mp.MemberId equals g.MemberId
            where mp.MemberId != memberId
               && mp.EnrollDate >= inicio && mp.EnrollDate < fin
               && (from o  in _db.Orders
                   join od in _db.OrderDetails on o.Id equals od.OrderId
                   join p  in _db.Products     on od.ProductId equals p.Id
                   where o.MemberId == mp.MemberId && o.Status == OrderStatus.Completed
                      && p.MembershipLevelId.HasValue && niveles.Contains(p.MembershipLevelId.Value)
                   select o.Id).Any()
            select new
            {
                mp.MemberId,
                Points = (from o  in _db.Orders
                          join od in _db.OrderDetails on o.Id equals od.OrderId
                          join p  in _db.Products     on od.ProductId equals p.Id
                          where o.MemberId == mp.MemberId && o.Status == OrderStatus.Completed
                          select od.Quantity * p.QualificationPoins).Sum()
            }).ToListAsync(ct);

        // Rango de por vida de cada miembro del equipo (y el propio) al cierre de la semana.
        var rangos = await (
            from h in _db.MemberRankHistories.AsNoTracking()
            where h.AchievedAt < fin
            join g in _db.GenealogyTree.AsNoTracking().CurrentUnder(me) on h.MemberId equals g.MemberId
            join d in _db.RankDefinitions.AsNoTracking() on h.RankDefinitionId equals d.Id
            group d.SortOrder by h.MemberId into gr
            select new { MemberId = gr.Key, Rango = gr.Max() }
        ).ToDictionaryAsync(x => x.MemberId, x => x.Rango, StringComparer.Ordinal, ct);

        // El camino de cada alta es el de su nodo VIGENTE, la misma fuente que usa el motor (CaminosVigentes), para que
        // la pantalla diga lo mismo que se paga aunque alguien tenga un nodo obsoleto.
        var caminos = await CaminosVigentes.DeAsync(_db, altas.Select(a => a.MemberId).ToList(), ct);
        var conCamino = altas
            .Where(a => caminos.ContainsKey(a.MemberId))
            .Select(a => new AltaBoost(a.MemberId, caminos[a.MemberId], a.Points))
            .ToList();

        // Al miembro solo lo afectan los ascendientes entre el alta y el: se recorre ese tramo del camino.
        var rangosDeNivel = tipos.Select(t => t.LifeTimeRank).ToList();
        var creditos = tipos.Select(_ => new List<(string, string)>()).ToList();
        foreach (var alta in conCamino)
        {
            var segmentos = CaminosVigentes.Segmentos(alta.HierarchyPath);
            var yo = Array.IndexOf(segmentos, memberId);
            if (yo < 0) continue;
            foreach (var (nivel, upline, pierna) in BoostCreditos.DeUnAlta(segmentos[yo..], rangosDeNivel,
                         id => rangos.TryGetValue(id, out var r) ? r : null))
                if (upline == memberId) creditos[nivel].Add((alta.MemberId, pierna));
        }

        var contados = tipos
            .Select((t, i) => BoostCreditos.Contados(creditos[i], t.NewMembers, t.MaxEnrollmentTeamPointsPerBranch)
                .ToHashSet(StringComparer.Ordinal))
            .ToList();

        return new SemanaBoost(inicio, me, tipos,
            conCamino,
            contados, rangos.TryGetValue(memberId, out var mio) ? mio : null);
    }

    private static int NivelDe(List<CommissionType> tipos, string nombre) =>
        tipos.FindIndex(t => t.Name.Contains(nombre, StringComparison.OrdinalIgnoreCase));

    // ─── Boost bonus week stats ───────────────────────────────────────────
    public async Task<BoostBonusWeekStatsView> GetBoostBonusWeekStatsAsync(
        string memberId, DateTime? week = null, CancellationToken ct = default)
    {
        var s     = await SemanaBoostAsync(memberId, week, ct);
        var fin   = s.Inicio.AddDays(7);
        var gold  = NivelDe(s.Tipos, "Gold");
        var plat  = NivelDe(s.Tipos, "Platinum");
        var puntosDe = s.Altas.ToDictionary(a => a.MemberId, a => a.Points, StringComparer.Ordinal);

        int Meta(int i, int porDefecto) => i < 0 ? porDefecto : s.Tipos[i].NewMembers;
        int Cuenta(int i) => i < 0 ? 0 : s.ContadosPorNivel[i].Count;
        int Puntos(int i) => i < 0 ? 0 : s.ContadosPorNivel[i].Sum(id => puntosDe.GetValueOrDefault(id));
        bool Califica(int i) => i >= 0 && Cuenta(i) > 0 && Cuenta(i) >= s.Tipos[i].NewMembers;

        var minProductPoints = await _db.Products.AsNoTracking()
            .Where(p => p.IsActive && !p.IsDeleted && p.QualificationPoins >= 6)
            .MinAsync(p => (int?)p.QualificationPoins, ct) ?? 6;

        var tipoIds = s.Tipos.Select(t => t.Id).ToList();
        var pagado = await _db.CommissionEarnings.AsNoTracking()
            .Where(e => e.BeneficiaryMemberId == memberId && tipoIds.Contains(e.CommissionTypeId)
                     && e.PeriodDate >= s.Inicio && e.PeriodDate < fin
                     && e.Status != CommissionEarningStatus.Cancelled)
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var calculado = await _db.CommissionPeriodRuns.AsNoTracking()
                            .AnyAsync(r => r.Bonus == CommissionPeriodRun.Boost && r.PeriodStart == s.Inicio, ct)
                     || await _db.CommissionEarnings.AsNoTracking()
                            .AnyAsync(e => tipoIds.Contains(e.CommissionTypeId)
                                        && e.PeriodDate >= s.Inicio && e.PeriodDate < fin, ct);

        var rango = s.MiRango is { } orden
            ? await _db.RankDefinitions.AsNoTracking().Where(d => d.SortOrder == orden)
                .Select(d => d.Name).FirstOrDefaultAsync(ct) ?? string.Empty
            : string.Empty;
        var alta = await AltaDeAsync(memberId, ct);

        int goldTarget = Meta(gold, 6), platinumTarget = Meta(plat, 12);
        return new BoostBonusWeekStatsView
        {
            WeekLabel            = $"Week of {s.Inicio:MMM d} - {s.Inicio.AddDays(6):MMM d, yyyy}",
            GoldCount            = Cuenta(gold),
            PlatinumCount        = Cuenta(plat),
            GoldTarget           = goldTarget,
            PlatinumTarget       = platinumTarget,
            GoldPoints           = Puntos(gold),
            GoldPointsTarget     = goldTarget * minProductPoints,
            PlatinumPoints       = Puntos(plat),
            PlatinumPointsTarget = platinumTarget * minProductPoints,
            WeekStart            = s.Inicio,
            FirstWeek            = LunesDe(alta ?? s.Inicio),
            IsCurrent            = s.Inicio == LunesDe(_clock.Now),
            LifetimeRankName     = rango,
            GoldQualified        = Califica(gold),
            PlatinumQualified    = Califica(plat),
            Calculated           = calculado,
            PaidAmount           = pagado
        };
    }

    // ─── Boost bonus enrollments of a week ────────────────────────────────
    public async Task<BoostEnrollmentsView> GetBoostBonusEnrollmentsAsync(
        string memberId, DateTime? week = null, CancellationToken ct = default)
    {
        var s = await SemanaBoostAsync(memberId, week, ct);
        var vista = new BoostEnrollmentsView { WeekStart = s.Inicio };
        if (s.Altas.Count == 0 || s.Nodo is null) return vista;

        var fin = s.Inicio.AddDays(7);
        // Los datos de cada alta, por el mismo tramo del arbol y la misma semana (sin un IN de ids). La suscripcion
        // va en su propia lectura y se elige en memoria: pedirla con FirstOrDefault dentro de la proyeccion la
        // traduce a un ROW_NUMBER sobre TODAS las suscripciones de la base (1,7 s con el millon para 19 altas).
        var altasDeLaSemana =
            from mp in _db.MemberProfiles.AsNoTracking()
            join g  in _db.GenealogyTree.AsNoTracking().CurrentUnder(s.Nodo) on mp.MemberId equals g.MemberId
            where mp.MemberId != memberId && mp.EnrollDate >= s.Inicio && mp.EnrollDate < fin
            select mp;
        var datos = await altasDeLaSemana
            .Select(mp => new
            {
                mp.MemberId,
                Nombre = mp.FirstName + " " + mp.LastName,
                mp.Email,
                mp.EnrollDate,
                OrderNo = _db.Orders
                    .Where(o => o.MemberId == mp.MemberId && o.Status == OrderStatus.Completed)
                    .OrderByDescending(o => o.CreationDate).ThenByDescending(o => o.Id)
                    .Select(o => o.OrderNo)
                    .FirstOrDefault()
            }).ToDictionaryAsync(x => x.MemberId, StringComparer.Ordinal, ct);
        var suscripciones = (await (
                from mp in altasDeLaSemana
                join x in _db.MembershipSubscriptions.AsNoTracking() on mp.MemberId equals x.MemberId
                where !x.IsDeleted
                select new { x.MemberId, x.Id, x.SubscriptionStatus, x.RenewalDate, x.CreationDate, Nivel = x.MembershipLevel!.Name }
            ).ToListAsync(ct))
            .GroupBy(x => x.MemberId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g
                .OrderByDescending(x => x.SubscriptionStatus == MembershipStatus.Active)
                .ThenByDescending(x => x.CreationDate).ThenByDescending(x => x.Id)
                .First(), StringComparer.Ordinal);

        string PiernaDe(string path)
        {
            var seg = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var yo  = Array.IndexOf(seg, memberId);
            return yo >= 0 && yo + 1 < seg.Length ? seg[yo + 1] : string.Empty;
        }

        var piernas = s.Altas.Select(a => PiernaDe(a.HierarchyPath)).Where(p => p.Length > 0).Distinct().ToList();
        var nombresDePierna = await _db.MemberProfiles.AsNoTracking()
            .Where(mp => piernas.Contains(mp.MemberId))
            .Select(mp => new { mp.MemberId, Nombre = mp.FirstName + " " + mp.LastName })
            .ToDictionaryAsync(x => x.MemberId, x => x.Nombre.Trim(), StringComparer.Ordinal, ct);

        List<BoostEnrollmentView> Lista(int nivel) => s.Altas
            .Where(a => datos.ContainsKey(a.MemberId))
            .Select(a =>
            {
                var d      = datos[a.MemberId];
                var sub    = suscripciones.GetValueOrDefault(a.MemberId);
                var pierna = PiernaDe(a.HierarchyPath);
                return new BoostEnrollmentView
                {
                    MemberId           = a.MemberId,
                    OrderNo            = d.OrderNo ?? a.MemberId,
                    MemberName         = d.Nombre.Trim(),
                    MembershipType     = sub?.Nivel ?? string.Empty,
                    Email              = d.Email ?? string.Empty,
                    LegName            = nombresDePierna.TryGetValue(pierna, out var n) ? n : pierna,
                    EnrollmentDate     = d.EnrollDate,
                    NextRebillingDate  = sub?.RenewalDate,
                    IsRebillingActive  = sub?.SubscriptionStatus == MembershipStatus.Active,
                    IsRebillingPending = sub?.SubscriptionStatus == MembershipStatus.Pending,
                    Points             = a.Points,
                    CountsForMe        = nivel >= 0 && s.ContadosPorNivel[nivel].Contains(a.MemberId)
                };
            })
            .OrderByDescending(x => x.CountsForMe)
            .ThenBy(x => x.EnrollmentDate)
            .ToList();

        vista.GoldEnrollments     = Lista(NivelDe(s.Tipos, "Gold"));
        vista.PlatinumEnrollments = Lista(NivelDe(s.Tipos, "Platinum"));
        return vista;
    }

    // ─── Car bonus list ───────────────────────────────────────────────────
    public async Task<PagedResult<CommissionEarningView>> GetCarBonusAsync(
        string memberId, int page, int pageSize,
        DateTime? from, DateTime? to,
        CancellationToken ct = default)
    {
        var query = _db.CommissionEarnings
            .AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId)
            .Where(c => from == null || c.EarnedDate >= from.Value)
            .Where(c => to   == null || c.EarnedDate <= to.Value)
            .Join(
                _db.CommissionTypes.Where(t => t.CommissionCategoryId == CarBonusCategoryId
                                            && t.Name.Contains("Car")),
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, ct2) => new { Earning = c, CommType = ct2 })
            .Join(
                _db.CommissionCategories,
                x   => x.CommType.CommissionCategoryId,
                cat => cat.Id,
                (x, cat) => new CommissionEarningView
                {
                    Id                 = x.Earning.Id,
                    CommissionTypeName = x.CommType.Name,
                    CategoryName       = cat.Name,
                    Amount             = x.Earning.Amount,
                    Status             = x.Earning.Status.ToString(),
                    EarnedDate         = x.Earning.EarnedDate,
                    PaymentDate        = x.Earning.PaymentDate,
                    PeriodDate         = x.Earning.PeriodDate
                });

        return await PageEarningsAsync(query, page, pageSize, ct);
    }

    // ─── Car bonus stats ──────────────────────────────────────────────────
    /// <summary>Las suscripciones activas al cierre del mes (dia 1 del siguiente), con su estado de entonces.</summary>
    private IQueryable<MembershipSubscription> ActivasAlCierreDe(DateTime mes) =>
        _db.MembershipSubscriptions.AsNoTracking()
            .ActivasAl(_db.MembershipStatusHistories.AsNoTracking(), mes.AddMonths(1));

    public async Task<CarBonusStatsView> GetCarBonusStatsAsync(
        string memberId, DateTime? month = null, CancellationToken ct = default)
    {
        var hoy = PrimeroDe(_clock.Now);
        var mes = PrimeroDe(month ?? _clock.Now);
        var fin = mes.AddMonths(1);

        // Resolve Car Bonus threshold from CommissionType config
        var carBonusType = await _db.CommissionTypes
            .AsNoTracking()
            .Where(t => t.Id == CarBonusTypeId && t.IsActive)
            .FirstOrDefaultAsync(ct);

        int teamPointsTarget     = carBonusType?.TeamPoints ?? 1000;
        int personalPointsTarget = carBonusType?.PersonalPoints ?? 6;

        var activas = ActivasAlCierreDe(mes);

        // El equipo activo al cierre del mes, uniendo el subarbol con las suscripciones en UNA consulta (sin
        // cargar los ids del equipo y volver a consultar con un IN).
        var me = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(memberId, ct); // Equipo por Node

        var activeSubs = me is null ? [] : await (
            from g in _db.GenealogyTree.AsNoTracking().CurrentUnder(me)
            where g.MemberId != memberId
            join s in activas on g.MemberId equals s.MemberId
            select new { s.MemberId, s.MembershipLevelId, s.CreationDate }
        ).ToListAsync(ct);

        // Pick highest-priority (latest) subscription per member and sum the level points.
        var totalPoints = activeSubs
            .GroupBy(s => s.MemberId)
            .Sum(g =>
            {
                var levelId = g.OrderByDescending(s => s.CreationDate).First().MembershipLevelId;
                return LevelPoints.TryGetValue(levelId, out var pts) ? pts : 0;
            });

        // Igual que el motor: embajador es quien tiene una suscripcion Elite o Turbo activa, y sus puntos
        // personales son los de su suscripcion activa mas reciente.
        var propias = await activas.Where(s => s.MemberId == memberId)
            .Select(s => new { s.MembershipLevelId, s.CreationDate })
            .ToListAsync(ct);
        var reciente       = propias.OrderByDescending(s => s.CreationDate).FirstOrDefault();
        var personalPoints = reciente is not null && LevelPoints.TryGetValue(reciente.MembershipLevelId, out var pp) ? pp : 0;
        var embajador      = propias.Any(s => s.MembershipLevelId is 3 or 4);

        var eligiblePoints  = totalPoints;
        var progressPercent = teamPointsTarget > 0
            ? (int)Math.Min(100, Math.Floor(eligiblePoints * 100.0 / teamPointsTarget))
            : 0;

        var pagado = await _db.CommissionEarnings.AsNoTracking()
            .Where(e => e.BeneficiaryMemberId == memberId && e.CommissionTypeId == CarBonusTypeId
                     && e.PeriodDate >= mes && e.PeriodDate < fin
                     && e.Status != CommissionEarningStatus.Cancelled)
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var calculado = await _db.CommissionPeriodRuns.AsNoTracking()
                            .AnyAsync(r => r.Bonus == CommissionPeriodRun.Car && r.PeriodStart == mes, ct)
                     || await _db.CommissionEarnings.AsNoTracking()
                            .AnyAsync(e => e.CommissionTypeId == CarBonusTypeId
                                        && e.PeriodDate >= mes && e.PeriodDate < fin, ct);
        var alta = await AltaDeAsync(memberId, ct);

        return new CarBonusStatsView
        {
            TotalPoints          = totalPoints,
            EligiblePoints       = eligiblePoints,
            ProgressPercent      = progressPercent,
            TeamPointsTarget     = teamPointsTarget,
            MonthLabel           = mes.ToString("MMMM yyyy"),
            Month                = mes,
            FirstMonth           = PrimeroDe(alta ?? mes),
            IsCurrent            = mes == hoy,
            PersonalPoints       = personalPoints,
            PersonalPointsTarget = personalPointsTarget,
            Qualified            = carBonusType is not null && embajador
                                && personalPoints >= personalPointsTarget && totalPoints >= teamPointsTarget,
            Calculated           = calculado,
            PaidAmount           = pagado
        };
    }

    // ─── Car bonus ambassadors ────────────────────────────────────────────
    public async Task<List<CarBonusAmbassadorView>> GetCarBonusAmbassadorsAsync(
        string memberId, DateTime? month = null, CancellationToken ct = default)
    {
        var me = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(memberId, ct); // Equipo por Node
        if (me is null) return new List<CarBonusAmbassadorView>();
        var activas = ActivasAlCierreDe(PrimeroDe(month ?? _clock.Now));

        // Car-bonus contribution comes only from downline members with a subscription ACTIVE at the close of the
        // month — JOIN the genealogy subtree straight to those subscriptions (+ profile).
        // Members with no active sub contribute 0, so they are not part of this breakdown.
        var rows = await (
            from g in _db.GenealogyTree.AsNoTracking().CurrentUnder(me)
            where g.MemberId != memberId
            join s in activas on g.MemberId equals s.MemberId
            join mp in _db.MemberProfiles.AsNoTracking() on g.MemberId equals mp.MemberId
            select new { mp.MemberId, mp.FirstName, mp.LastName, s.MembershipLevelId, s.CreationDate }
        ).ToListAsync(ct);

        if (rows.Count == 0)
            return new List<CarBonusAmbassadorView>();

        return rows
            .GroupBy(r => r.MemberId)
            .Select(g =>
            {
                var first   = g.First();
                var levelId = g.OrderByDescending(s => s.CreationDate).First().MembershipLevelId;
                var pts     = LevelPoints.TryGetValue(levelId, out var p) ? p : 0;
                return new CarBonusAmbassadorView
                {
                    MemberId       = first.MemberId,
                    AmbassadorName = $"{first.FirstName} {first.LastName}".Trim(),
                    TotalPoints    = pts,
                    EligiblePoints = pts
                };
            })
            .OrderByDescending(x => x.TotalPoints)
            .ThenBy(x => x.AmbassadorName)
            .ToList();
    }

    // ─── Car bonus branch ─────────────────────────────────────────────────
    public async Task<CarBonusBranchView> GetCarBonusBranchAsync(
        string branchMemberId, DateTime? month = null, CancellationToken ct = default)
    {
        var me      = await _db.GenealogyTree.AsNoTracking().NodeOfAsync(branchMemberId, ct); // La rama por Node
        var activas = ActivasAlCierreDe(PrimeroDe(month ?? _clock.Now));

        // Contributing members in the branch (the ambassador + downline WITH a subscription active at the close
        // of the month) via a single JOIN. Members without one contribute 0 points and aren't part of the breakdown.
        var rows = await (
            from g in (me is null
                ? _db.GenealogyTree.AsNoTracking().Where(x => x.MemberId == branchMemberId)
                : _db.GenealogyTree.AsNoTracking().CurrentUnder(me))   // la rama incluye al propio embajador
            join s in activas on g.MemberId equals s.MemberId
            join mp in _db.MemberProfiles.AsNoTracking() on g.MemberId equals mp.MemberId
            select new { mp.MemberId, mp.FirstName, mp.LastName, s.MembershipLevelId, s.EndDate, s.LastOrderId, s.CreationDate }
        ).ToListAsync(ct);

        if (rows.Count == 0)
            return new CarBonusBranchView();

        // Latest active subscription per member.
        var byMember = rows
            .GroupBy(r => r.MemberId)
            .Select(g => g.OrderByDescending(s => s.CreationDate).First())
            .ToList();

        var levelIds = byMember.Select(s => s.MembershipLevelId).Distinct().ToList();
        var levels   = await _db.MembershipLevels.AsNoTracking()
            .Where(l => levelIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Name })
            .ToDictionaryAsync(l => l.Id, l => l.Name, ct);

        var orderIds = byMember.Where(s => s.LastOrderId != null).Select(s => s.LastOrderId!).Distinct().ToList();
        var orderNos = await _db.Orders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id))
            .Select(o => new { o.Id, o.OrderNo })
            .ToDictionaryAsync(o => o.Id, o => o.OrderNo ?? string.Empty, ct);

        var members = byMember
            .Select(s =>
            {
                var pts       = LevelPoints.TryGetValue(s.MembershipLevelId, out var p) ? p : 0;
                var levelName = levels.TryGetValue(s.MembershipLevelId, out var ln) ? ln : "—";
                var orderNo   = s.LastOrderId != null && orderNos.TryGetValue(s.LastOrderId, out var on) ? on : "—";
                return new CarBonusBranchMemberView
                {
                    OrderNo         = orderNo,
                    FullName        = $"{s.FirstName} {s.LastName}".Trim(),
                    MembershipLevel = levelName,
                    ExpirationDate  = s.EndDate,
                    Points          = pts
                };
            })
            .OrderByDescending(x => x.Points)
            .ThenBy(x => x.FullName)
            .ToList();

        return new CarBonusBranchView { Members = members };
    }

    // ─────────────────────────────────────────────────────────────────────
    // Private helpers
    // ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns earnings for a member filtered by category (and optional type-name substring),
    /// joined to category for the response, paged.
    /// </summary>
    private async Task<PagedResult<CommissionEarningView>> GetCategoryPagedAsync(
        string memberId, int page, int pageSize,
        int categoryId, string? nameContains, bool includeDescription,
        int? year = null, int? month = null,
        CancellationToken ct = default)
    {
        var typeFilter = nameContains is null
            ? _db.CommissionTypes.Where(t => t.CommissionCategoryId == categoryId)
            : _db.CommissionTypes.Where(t => t.CommissionCategoryId == categoryId && t.Name.Contains(nameContains));

        // Year / month filter on EarnedDate. Both are optional; supplying
        // year alone returns the whole year, year+month a single month, and
        // omitting both falls through unfiltered.
        var earningsQ = _db.CommissionEarnings.AsNoTracking()
            .Where(c => c.BeneficiaryMemberId == memberId);
        if (year.HasValue)  earningsQ = earningsQ.Where(c => c.EarnedDate.Year  == year.Value);
        if (month.HasValue && month.Value >= 1 && month.Value <= 12)
            earningsQ = earningsQ.Where(c => c.EarnedDate.Month == month.Value);

        var earnings = earningsQ
            .Join(
                typeFilter,
                c   => c.CommissionTypeId,
                ct2 => ct2.Id,
                (c, ct2) => new { Earning = c, CommType = ct2 });

        IQueryable<CommissionEarningView> query;
        if (includeDescription)
        {
            query = earnings.Join(
                _db.CommissionCategories,
                x   => x.CommType.CommissionCategoryId,
                cat => cat.Id,
                (x, cat) => new CommissionEarningView
                {
                    Id                 = x.Earning.Id,
                    CommissionTypeName = x.CommType.Name,
                    CategoryName       = cat.Name,
                    Description        = x.Earning.Notes,
                    Amount             = x.Earning.Amount,
                    Status             = x.Earning.Status.ToString(),
                    EarnedDate         = x.Earning.EarnedDate,
                    PaymentDate        = x.Earning.PaymentDate,
                    PeriodDate         = x.Earning.PeriodDate
                });
        }
        else
        {
            query = earnings.Join(
                _db.CommissionCategories,
                x   => x.CommType.CommissionCategoryId,
                cat => cat.Id,
                (x, cat) => new CommissionEarningView
                {
                    Id                 = x.Earning.Id,
                    CommissionTypeName = x.CommType.Name,
                    CategoryName       = cat.Name,
                    Amount             = x.Earning.Amount,
                    Status             = x.Earning.Status.ToString(),
                    EarnedDate         = x.Earning.EarnedDate,
                    PaymentDate        = x.Earning.PaymentDate,
                    PeriodDate         = x.Earning.PeriodDate
                });
        }

        return await PageEarningsAsync(query, page, pageSize, ct);
    }

    private static async Task<PagedResult<CommissionEarningView>> PageEarningsAsync(
        IQueryable<CommissionEarningView> query, int page, int pageSize, CancellationToken ct)
    {
        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(c => c.EarnedDate)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<CommissionEarningView>
        {
            Items      = items,
            TotalCount = totalCount,
            Page       = page,
            PageSize   = pageSize
        };
    }
}
