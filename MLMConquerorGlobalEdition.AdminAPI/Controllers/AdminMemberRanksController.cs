using MediatR;
using Microsoft.AspNetCore.Authorization;
using MLMConquerorGlobalEdition.AdminAPI.Features.Ranks.SetLifetimeRank;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.Repository.Services.Ranks;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SharedKernel.Interfaces;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

/// <summary>
/// Rank data for a specific member — used by Admin Member Profile Dual Team / Residuals tab.
/// Routes: /api/v1/admin/members/{memberId}/ranks/*
///
/// All rank computation is delegated to <see cref="IRankComputationService"/> so admin
/// and bizcenter views always agree. Do NOT add rank-qualification or threshold logic here.
/// </summary>
[ApiController]
[Route("api/v1/admin/members/{memberId}/ranks")]
[Authorize(Roles = "SuperAdmin,Admin")]
public class AdminMemberRanksController : ControllerBase
{
    private readonly AppDbContext            _db;
    private readonly IRankComputationService _ranks;
    private readonly IMediator               _mediator;

    public AdminMemberRanksController(AppDbContext db, IRankComputationService ranks, IMediator mediator)
    {
        _db       = db;
        _ranks    = ranks;
        _mediator = mediator;
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(string memberId, CancellationToken ct = default)
    {
        var s   = await _ranks.GetSummaryAsync(memberId, ct);
        var dto = new RankDashboardDto
        {
            CurrentRankName                     = s.CurrentRankName ?? "—",
            NextRankName                        = s.NextRankName    ?? "—",
            LifetimeRankName                    = s.LifetimeRankName ?? "—",
            CurrentRankDualTeamPoints           = s.CurrentRankDualTeamPoints,
            CurrentRankEnrollmentPoints         = s.CurrentRankEnrollmentPoints,
            CurrentRankEligibleDualTeamPoints   = s.CurrentRankEligibleDualTeamPoints,
            CurrentRankEligibleEnrollmentPoints = s.CurrentRankEligibleEnrollmentPoints,
            NextRankDualTeamPoints              = s.NextRankDualTeamPoints,
            NextRankEnrollmentPoints            = s.NextRankEnrollmentPoints,
            NextRankEligibleDualTeamPoints      = s.NextRankEligibleDualTeamPoints,
            NextRankEligibleEnrollmentPoints    = s.NextRankEligibleEnrollmentPoints
        };
        return Ok(ApiResponse<RankDashboardDto>.Ok(dto));
    }

    /// <summary>
    /// PUT /lifetime — fija el rango de por vida del miembro (override del admin). Coherente: el de por vida y el vigente
    /// quedan en el rango indicado, el Rank Achievement no paga lo fijado a mano y queda auditado (SetLifetimeRankHandler).
    /// </summary>
    [HttpPut("lifetime")]
    public async Task<IActionResult> SetLifetimeRank(
        string memberId,
        [FromBody] SetLifetimeRankRequest request,
        CancellationToken ct = default)
    {
        var result = await _mediator.Send(new SetLifetimeRankCommand(memberId, request.RankDefinitionId), ct);
        if (!result.IsSuccess)
            return result.ErrorCode == "MEMBER_NOT_FOUND"
                ? NotFound(ApiResponse<object>.Fail(result.ErrorCode, result.Error!))
                : BadRequest(ApiResponse<object>.Fail(result.ErrorCode!, result.Error!));

        var name = result.Value!.RankName;
        return Ok(ApiResponse<object>.Ok(new { message = $"Lifetime rank set to '{name}'.", rankName = name }));
    }

    public class RankDashboardDto
    {
        public string CurrentRankName                     { get; set; } = string.Empty;
        public string NextRankName                        { get; set; } = string.Empty;
        public string LifetimeRankName                    { get; set; } = string.Empty;
        public int    CurrentRankDualTeamPoints           { get; set; }
        public int    CurrentRankEnrollmentPoints         { get; set; }
        /// <summary>Eligible (capped) dual-team points toward current rank.
        /// 0 when the dimension does not apply at this rank.</summary>
        public int    CurrentRankEligibleDualTeamPoints   { get; set; }
        public int    CurrentRankEligibleEnrollmentPoints { get; set; }
        public int    NextRankDualTeamPoints              { get; set; }
        public int    NextRankEnrollmentPoints            { get; set; }
        public int    NextRankEligibleDualTeamPoints      { get; set; }
        public int    NextRankEligibleEnrollmentPoints    { get; set; }
    }

    public class RankDefinitionDto
    {
        public int    Id        { get; set; }
        public string Name      { get; set; } = string.Empty;
        public int    SortOrder { get; set; }
    }

    public class SetLifetimeRankRequest
    {
        public int RankDefinitionId { get; set; }
    }
}
