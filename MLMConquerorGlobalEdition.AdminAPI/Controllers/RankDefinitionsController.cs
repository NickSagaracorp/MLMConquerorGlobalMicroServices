using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.RankRequirements;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.Ranks;
using MLMConquerorGlobalEdition.AdminAPI.Features.RankRequirements.GetRankDashboard;
using MLMConquerorGlobalEdition.AdminAPI.Mappings;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Queries;
using MLMConquerorGlobalEdition.SharedKernel;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

[ApiController]
[Route("api/v1/admin/rank-definitions")]
[Authorize(Roles = "SuperAdmin,Admin")]
public class RankDefinitionsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ICacheService _cache;
    private readonly IMediator _mediator;

    public RankDefinitionsController(AppDbContext db, ICacheService cache, IMediator mediator)
    {
        _db = db;
        _cache = cache;
        _mediator = mediator;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct = default)
    {
        var items = await _db.RankDefinitions.AsNoTracking().OrderBy(x => x.SortOrder).ToListAsync(ct);
        return Ok(ApiResponse<IEnumerable<RankDefinitionDto>>.Ok(items.Select(x => x.ToDto())));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        var entity = await _db.RankDefinitions.AsNoTracking()
            .Include(x => x.Requirements)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<RankDefinitionDto>.Fail("RANK_NOT_FOUND", $"Rank definition '{id}' not found."));

        return Ok(ApiResponse<RankDefinitionDto>.Ok(entity.ToDto()));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRankDefinitionDto dto, CancellationToken ct = default)
    {
        var entity = dto.ToNewEntity();
        entity.CreatedBy = User.Identity?.Name ?? "admin";
        await _db.RankDefinitions.AddAsync(entity, ct);
        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.RankDefinitions, ct);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, ApiResponse<RankDefinitionDto>.Ok(entity.ToDto()));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateRankDefinitionDto dto, CancellationToken ct = default)
    {
        var entity = await _db.RankDefinitions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<RankDefinitionDto>.Fail("RANK_NOT_FOUND", $"Rank definition '{id}' not found."));

        dto.ApplyTo(entity);
        entity.LastUpdateBy = User.Identity?.Name ?? "admin";
        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.RankDefinitions, ct);
        return Ok(ApiResponse<RankDefinitionDto>.Ok(entity.ToDto()));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var entity = await _db.RankDefinitions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<object>.Fail("RANK_NOT_FOUND", $"Rank definition '{id}' not found."));

        entity.Status = RankDefinitionStatus.Inactive;
        entity.LastUpdateBy = User.Identity?.Name ?? "admin";
        await _db.SaveChangesAsync(ct);
        await _cache.RemoveAsync(CacheKeys.RankDefinitions, ct);
        return Ok(ApiResponse<object>.Ok(new { }, "Rank definition deactivated."));
    }

    /// <summary>
    /// Panel global de rangos (/admin/config/ranks/dashboard). La UNICA accion con esta ruta: la copia que habia en
    /// RankRequirementsController la hacia ambigua. Los conteos van en SQL (GetRankDashboardHandler).
    /// </summary>
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct = default)
    {
        var result = await _mediator.Send(new GetRankDashboardQuery(), ct);
        if (!result.IsSuccess)
            return BadRequest(ApiResponse<RankDashboardDto>.Fail(result.ErrorCode!, result.Error!));
        return Ok(ApiResponse<RankDashboardDto>.Ok(result.Value!));
    }

}
