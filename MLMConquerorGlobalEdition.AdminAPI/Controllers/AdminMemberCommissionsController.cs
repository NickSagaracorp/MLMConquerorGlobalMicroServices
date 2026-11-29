using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Entities.Membership;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Commissions;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

/// <summary>
/// Commission data for a specific member — used by Admin Member Profile commissions tab.
/// Routes: /api/v1/admin/members/{memberId}/commissions/*
///
/// All read endpoints are thin pass-throughs to <see cref="ICommissionsService"/> — the
/// single source of truth shared with BizCenter. Admin-only mutations (FSB backfill) and
/// admin-shaped reports (week-selector enrollments) remain inline.
/// </summary>
[ApiController]
[Route("api/v1/admin/members/{memberId}/commissions")]
[Authorize(Roles = "SuperAdmin,Admin")]
public class AdminMemberCommissionsController : ControllerBase
{
    private readonly AppDbContext        _db;
    private readonly ICommissionsService _service;

    public AdminMemberCommissionsController(AppDbContext db, ICommissionsService service)
    {
        _db      = db;
        _service = service;
    }

    // ─── Summary & Overview ───────────────────────────────────────────────

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(string memberId, CancellationToken ct = default)
        => Ok(ApiResponse<CommissionSummaryView>.Ok(await _service.GetSummaryAsync(memberId, ct)));

    [HttpGet]
    public async Task<IActionResult> GetCommissions(
        string memberId,
        [FromQuery] int     page     = 1,
        [FromQuery] int     pageSize = 20,
        [FromQuery] string? status   = null,
        [FromQuery] string? from     = null,
        [FromQuery] string? to       = null,
        CancellationToken ct = default)
    {
        DateTime? fromDate = DateTime.TryParse(from, out var f) ? f : null;
        DateTime? toDate   = DateTime.TryParse(to,   out var t) ? t.AddDays(1) : null;

        var result = await _service.GetCommissionsAsync(memberId, page, pageSize, status, fromDate, toDate, ct);
        return Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(result));
    }

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory(string memberId, CancellationToken ct = default)
        => Ok(ApiResponse<List<CommissionHistoryYearView>>.Ok(await _service.GetHistoryAsync(memberId, ct)));

    [HttpGet("breakdown")]
    public async Task<IActionResult> GetBreakdown(
        string memberId,
        [FromQuery] DateTime  paymentDate,
        [FromQuery] DateTime? earnedDate = null,
        CancellationToken ct = default)
        => Ok(ApiResponse<List<CommissionBreakdownView>>.Ok(
            await _service.GetBreakdownAsync(memberId, paymentDate, earnedDate, ct)));

    [HttpGet("month-breakdown")]
    public async Task<IActionResult> GetMonthBreakdown(
        string memberId,
        [FromQuery] int year,
        [FromQuery] int month,
        CancellationToken ct = default)
        => Ok(ApiResponse<List<CommissionMonthBreakdownView>>.Ok(
            await _service.GetMonthBreakdownAsync(memberId, year, month, ct)));

    // ─── Dual Residual ────────────────────────────────────────────────────

    [HttpGet("dual-residual")]
    public async Task<IActionResult> GetDualResidual(
        string memberId,
        [FromQuery] int  page     = 1,
        [FromQuery] int  pageSize = 10,
        [FromQuery] int? year     = null,
        [FromQuery] int? month    = null,
        CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(
            await _service.GetDualResidualAsync(memberId, page, pageSize, year, month, ct)));

    /// <summary>GET /api/v1/admin/members/{memberId}/commissions/dual-residual/chart
    /// — last N (default 6) monthly aggregates for the residuals histogram.</summary>
    [HttpGet("dual-residual/chart")]
    public async Task<IActionResult> GetDualResidualChart(
        string memberId,
        [FromQuery] int months = 6,
        CancellationToken ct = default)
        => Ok(ApiResponse<List<MLMConquerorGlobalEdition.Repository.Services.Commissions.MonthlyAmountView>>.Ok(
            await _service.GetDualResidualChartAsync(memberId, months, ct)));

    /// <summary>GET /api/v1/admin/members/{memberId}/commissions/dual-residual/daily — el mismo
    /// historial que ve el miembro (DailyResidualEarnings), para la pestaña de residuales del perfil.</summary>
    [HttpGet("dual-residual/daily")]
    public async Task<IActionResult> GetDailyResiduals(
        string memberId,
        [FromServices] IDailyResidualReportService residuals,
        [FromQuery] int? year     = null,
        [FromQuery] int? month    = null,
        [FromQuery] int  page     = 1,
        [FromQuery] int  pageSize = 10,
        CancellationToken ct = default)
        => Ok(ApiResponse<DailyResidualHistoryView>.Ok(
            await residuals.GetHistoryAsync(memberId, year, month, page, pageSize, ct)));

    /// <summary>GET /api/v1/admin/members/{memberId}/commissions/dual-residual/points-history — los puntos del
    /// miembro en cada dia de la foto diaria (45 dias) y los de ahora; lo mismo que ve el miembro.</summary>
    [HttpGet("dual-residual/points-history")]
    public async Task<IActionResult> GetDailyPointsHistory(
        string memberId,
        [FromServices] IDailyPointsHistoryService foto,
        CancellationToken ct = default)
        => Ok(ApiResponse<DailyPointsHistoryView>.Ok(await foto.GetHistoryAsync(memberId, ct)));

    // ─── Fast Start Bonus ─────────────────────────────────────────────────

    [HttpGet("fast-start-bonus/summary")]
    public async Task<IActionResult> GetFastStartBonusSummary(string memberId, CancellationToken ct = default)
        => Ok(ApiResponse<CommissionBonusSummaryView>.Ok(
            await _service.GetFastStartBonusSummaryAsync(memberId, ct)));

    [HttpGet("fast-start-bonus")]
    public async Task<IActionResult> GetFastStartBonus(
        string memberId,
        [FromQuery] int page     = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(
            await _service.GetFastStartBonusAsync(memberId, page, pageSize, ct)));

    // ─── Presidential Bonus ───────────────────────────────────────────────

    [HttpGet("presidential-bonus/summary")]
    public async Task<IActionResult> GetPresidentialBonusSummary(string memberId, CancellationToken ct = default)
        => Ok(ApiResponse<CommissionBonusSummaryView>.Ok(
            await _service.GetPresidentialBonusSummaryAsync(memberId, ct)));

    [HttpGet("presidential-bonus")]
    public async Task<IActionResult> GetPresidentialBonus(
        string memberId,
        [FromQuery] int page     = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(
            await _service.GetPresidentialBonusAsync(memberId, page, pageSize, ct)));

    // ─── Boost Bonus ──────────────────────────────────────────────────────

    [HttpGet("boost-bonus/week-stats")]
    public async Task<IActionResult> GetBoostBonusWeekStats(
        string memberId, [FromQuery] DateTime? week = null, CancellationToken ct = default)
        => Ok(ApiResponse<BoostBonusWeekStatsView>.Ok(
            await _service.GetBoostBonusWeekStatsAsync(memberId, week, ct)));

    [HttpGet("boost-bonus/summary")]
    public async Task<IActionResult> GetBoostBonusSummary(string memberId, CancellationToken ct = default)
        => Ok(ApiResponse<BoostBonusMemberSummaryView>.Ok(
            await _service.GetBoostBonusMemberSummaryAsync(memberId, ct)));

    [HttpGet("boost-bonus")]
    public async Task<IActionResult> GetBoostBonus(
        string memberId,
        [FromQuery] int page     = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(
            await _service.GetBoostBonusAsync(memberId, page, pageSize, ct)));

    /// <summary>GET /boost-bonus/enrollments?week=yyyy-MM-dd — altas de esa semana en el equipo (el mismo servicio que el BizCenter).</summary>
    [HttpGet("boost-bonus/enrollments")]
    public async Task<IActionResult> GetBoostBonusEnrollments(
        string memberId, [FromQuery] DateTime? week = null, CancellationToken ct = default)
        => Ok(ApiResponse<BoostEnrollmentsView>.Ok(
            await _service.GetBoostBonusEnrollmentsAsync(memberId, week, ct)));

    // ─── Car Bonus ────────────────────────────────────────────────────────

    [HttpGet("car-bonus")]
    public async Task<IActionResult> GetCarBonus(
        string memberId,
        [FromQuery] int page     = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? from = null,
        [FromQuery] string? to   = null,
        CancellationToken ct = default)
    {
        DateTime? fromDate = DateTime.TryParse(from, out var f) ? f : null;
        DateTime? toDate   = DateTime.TryParse(to,   out var t) ? t.AddDays(1) : null;

        var result = await _service.GetCarBonusAsync(memberId, page, pageSize, fromDate, toDate, ct);
        return Ok(ApiResponse<PagedResult<CommissionEarningView>>.Ok(result));
    }

    [HttpGet("car-bonus/stats")]
    public async Task<IActionResult> GetCarBonusStats(
        string memberId, [FromQuery] DateTime? month = null, CancellationToken ct = default)
        => Ok(ApiResponse<CarBonusStatsView>.Ok(await _service.GetCarBonusStatsAsync(memberId, month, ct)));

    [HttpGet("car-bonus/ambassadors")]
    public async Task<IActionResult> GetCarBonusAmbassadors(
        string memberId, [FromQuery] DateTime? month = null, CancellationToken ct = default)
        => Ok(ApiResponse<List<CarBonusAmbassadorView>>.Ok(
            await _service.GetCarBonusAmbassadorsAsync(memberId, month, ct)));

    [HttpGet("car-bonus/ambassadors/{branchMemberId}/branch")]
    public async Task<IActionResult> GetCarBonusBranch(
        string branchMemberId, [FromQuery] DateTime? month = null, CancellationToken ct = default)
        => Ok(ApiResponse<CarBonusBranchView>.Ok(await _service.GetCarBonusBranchAsync(branchMemberId, month, ct)));

    // ─── Fast Start Bonus — Admin Backfill (mutating, admin-only) ─────────

    /// <summary>
    /// POST /fast-start-bonus/backfill — paga a mano el FSB de un miembro que ya califica y no cobro, con la MISMA
    /// regla que el alta y el barrido (<see cref="FastStartReglas"/>): dos reclutas Elite/Turbo activos a la vez en la
    /// ventana, mitad ya y mitad retenida, y si la ventana 1 se gano en la extendida las 2 y 3 no se pagan.
    /// Sin <paramref name="window"/> evalua las ventanas abiertas ahora; con ella, esa ventana aunque haya cerrado.
    /// Con <paramref name="force"/>=true corrige una ventana ya pagada: cancela su primera mitad Y sus partes
    /// retenidas (no las deja vivas para no duplicar la segunda mitad) y la recalcula. Si alguna de esas ganancias
    /// ya esta pagada no se corrige aqui: hace falta un reverso.
    /// </summary>
    [HttpPost("fast-start-bonus/backfill")]
    public async Task<IActionResult> BackfillFastStartBonus(
        string memberId,
        [FromQuery] bool force  = false,
        [FromQuery] int? window = null,
        CancellationToken ct    = default)
    {
        var now   = HoraNuevaYork.Ahora;
        var actor = User.Identity?.Name ?? "admin-backfill";

        var memberUserId = await _db.MemberProfiles
            .AsNoTracking()
            .Where(m => m.MemberId == memberId)
            .Select(m => m.UserId)
            .FirstOrDefaultAsync(ct);

        if (memberUserId == default)
            return NotFound(ApiResponse<object>.Fail("MEMBER_NOT_FOUND", "Member profile not found."));

        var countdown = await _db.CommissionCountDowns
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.MemberId == memberUserId, ct);

        if (countdown is null)
            return NotFound(ApiResponse<object>.Fail("COUNTDOWN_NOT_FOUND", "No FSB countdown record found for this member."));

        var tipos = await FastStartReglas.TiposAsync(_db, ct);

        int? corregir = null;
        if (force)
        {
            // La ventana a corregir: la pedida o, sin ella, la primera abierta ahora.
            var v = FastStartReglas.Ventanas.De(countdown);
            corregir = window ?? new[] { (1, v.W1Start, v.W1End), (1, v.W1xStart, v.W1xEnd), (2, v.W2Start, v.W2End), (3, v.W3Start, v.W3End) }
                .Where(x => x.Item2 != default && x.Item2 <= now && now <= x.Item3)
                .Select(x => (int?)x.Item1)
                .FirstOrDefault();
            if (corregir is null || !tipos.TryGetValue(corregir.Value, out var tipo))
                return Ok(ApiResponse<object>.Ok(new { message = "No FSB window to correct — no open window or no active type for it." }));

            var anteriores = await _db.CommissionEarnings
                .Where(e => e.BeneficiaryMemberId == memberId
                         && e.CommissionTypeId == tipo.Id
                         && e.Status != CommissionEarningStatus.Cancelled)
                .ToListAsync(ct);
            if (anteriores.Any(e => e.Status == CommissionEarningStatus.Paid))
                return Ok(ApiResponse<object>.Ok(new
                {
                    message = $"FSB Window {corregir} has a paid part; it cannot be corrected with force. Reverse it first."
                }));

            // La primera mitad y TODAS sus partes retenidas (OnHold o ya liberadas sin pagar).
            foreach (var e in anteriores)
            {
                e.Cancel($"[CORRECTED] {e.Notes}");
                e.LastUpdateDate = now;
                e.LastUpdateBy   = actor;
            }
        }

        var (pagos, asientos) = await FastStartReglas.CalcularPatrocinadorAsync(
            _db, memberId, now, actor,
            // Con force el pedido de origen va unico: la fila cancelada conserva el suyo (indice unico pedido+tipo).
            pedidoDeOrigen: async pago => force
                ? $"BACKFILL-{Guid.NewGuid():N}"
                : await FastStartReglas.UltimoPedidoAsync(_db, pago.R2.MemberId, ct) ?? $"ADMIN-BACKFILL-{memberId}-W{pago.Ventana}",
            soloVentana: window,
            ignorarGanada: corregir,
            ct: ct);

        if (pagos.Count == 0)
        {
            // Lo cancelado solo se guarda si de verdad se recalcula.
            return Ok(ApiResponse<object>.Ok(new
            {
                message = "No eligible FSB window found — closed, expired, already earned, lost after an extended Window 1, " +
                          "or fewer than 2 Elite/Turbo members active at the same time in the window."
            }));
        }

        await _db.SaveChangesAsync(ct);

        var guardado = await _db.CommissionCountDowns.AsNoTracking().FirstAsync(c => c.MemberId == memberUserId, ct);
        var primera  = pagos[0];
        return Ok(ApiResponse<object>.Ok(new
        {
            message       = $"FSB Window {string.Join(", ", pagos.Select(p => p.Ventana))} commission recorded successfully.",
            window        = primera.Ventana,
            amount        = asientos.Where(e => e.Status == CommissionEarningStatus.Pending).Sum(e => e.Amount),
            eligibleCount = FastStartReglas.ReclutasPorVentana,
            notes         = $"{primera.R1.Nombre} — {primera.R2.Nombre}",
            nextW2Start   = pagos.Any(p => p.Ventana == 1) ? (DateTime?)guardado.FastStartBonus2Start : null,
            nextW2End     = pagos.Any(p => p.Ventana == 1) ? (DateTime?)guardado.FastStartBonus2End   : null,
            nextW3Start   = pagos.Any(p => p.Ventana == 2) ? (DateTime?)guardado.FastStartBonus3Start : null,
            nextW3End     = pagos.Any(p => p.Ventana == 2) ? (DateTime?)guardado.FastStartBonus3End   : null
        }));
    }
}
