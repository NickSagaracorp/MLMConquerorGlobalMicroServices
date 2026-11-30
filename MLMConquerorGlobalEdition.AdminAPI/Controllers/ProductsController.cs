using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.Products;
using MLMConquerorGlobalEdition.AdminAPI.Mappings;
using MLMConquerorGlobalEdition.AdminAPI.Services;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Domain.Entities.Orders;
using MLMConquerorGlobalEdition.SharedKernel;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.AdminAPI.Controllers;

[ApiController]
[Route("api/v1/admin/products")]
[Authorize(Roles = "SuperAdmin,Admin")]
public class ProductsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IHtmlSanitizerService _sanitizer;
    private readonly ICacheService _cache;

    private static readonly IReadOnlySet<string> _allowedThemes = new HashSet<string>
    {
        "theme-product-guest",
        "theme-product-vip",
        "theme-product-elite",
        "theme-product-turbo"
    };

    public ProductsController(AppDbContext db, IHtmlSanitizerService sanitizer, ICacheService cache)
    {
        _db        = db;
        _sanitizer = sanitizer;
        _cache     = cache;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] PagedRequest request, CancellationToken ct = default)
    {
        var query = _db.Products.AsNoTracking();
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(x => x.Name)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);

        var result = new PagedResult<ProductDto>
        {
            Items = items.Select(x => x.ToDto()),
            TotalCount = total,
            Page = request.Page,
            PageSize = request.PageSize
        };

        return Ok(ApiResponse<PagedResult<ProductDto>>.Ok(result));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id, CancellationToken ct = default)
    {
        var entity = await _db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<ProductDto>.Fail("PRODUCT_NOT_FOUND", $"Product '{id}' not found."));

        return Ok(ApiResponse<ProductDto>.Ok(entity.ToDto()));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateProductDto dto, CancellationToken ct = default)
    {
        if (dto.ThemeClass is not null && !_allowedThemes.Contains(dto.ThemeClass))
            return BadRequest(ApiResponse<ProductDto>.Fail("INVALID_THEME", $"ThemeClass '{dto.ThemeClass}' is not allowed."));

        var entity = dto.ToNewEntity();
        entity.Description      = _sanitizer.Sanitize(dto.Description);
        entity.DescriptionPromo = string.IsNullOrWhiteSpace(dto.DescriptionPromo)
            ? null
            : _sanitizer.Sanitize(dto.DescriptionPromo);
        entity.ThemeClass  = dto.ThemeClass;
        entity.CreatedBy   = User.Identity?.Name ?? "admin";

        await _db.Products.AddAsync(entity, ct);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, ApiResponse<ProductDto>.Ok(entity.ToDto()));
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateProductDto dto, CancellationToken ct = default)
    {
        if (dto.ThemeClass is not null && !_allowedThemes.Contains(dto.ThemeClass))
            return BadRequest(ApiResponse<ProductDto>.Fail("INVALID_THEME", $"ThemeClass '{dto.ThemeClass}' is not allowed."));

        var entity = await _db.Products.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<ProductDto>.Fail("PRODUCT_NOT_FOUND", $"Product '{id}' not found."));

        dto.ApplyTo(entity);
        entity.Description      = _sanitizer.Sanitize(dto.Description);
        entity.DescriptionPromo = string.IsNullOrWhiteSpace(dto.DescriptionPromo)
            ? null
            : _sanitizer.Sanitize(dto.DescriptionPromo);
        entity.ThemeClass    = dto.ThemeClass;
        entity.LastUpdateBy  = User.Identity?.Name ?? "admin";

        await _db.SaveChangesAsync(ct);
        return Ok(ApiResponse<ProductDto>.Ok(entity.ToDto()));
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id, CancellationToken ct = default)
    {
        var entity = await _db.Products.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null)
            return NotFound(ApiResponse<object>.Fail("PRODUCT_NOT_FOUND", $"Product '{id}' not found."));

        entity.IsDeleted = true;
        entity.DeletedAt = HoraNuevaYork.Ahora;
        entity.DeletedBy = User.Identity?.Name ?? "admin";
        await _db.SaveChangesAsync(ct);
        return Ok(ApiResponse<object>.Ok(new { }, "Product deleted."));
    }

    // ─── Descripcion en otros idiomas (una fila por idioma; el nombre no se traduce) ───

    [HttpGet("{id}/translations")]
    public async Task<IActionResult> GetTranslations(string id, CancellationToken ct = default)
    {
        if (!await _db.Products.AsNoTracking().AnyAsync(p => p.Id == id && !p.IsDeleted, ct))
            return NotFound(ApiResponse<object>.Fail("PRODUCT_NOT_FOUND", $"Product '{id}' not found."));

        var items = await _db.ProductTranslations.AsNoTracking()
            .Where(t => t.ProductId == id)
            .OrderBy(t => t.LanguageCode)
            .Select(t => new ProductTranslationDto
            {
                LanguageCode   = t.LanguageCode,
                Description    = t.Description,
                LastUpdateDate = t.LastUpdateDate,
                LastUpdateBy   = t.LastUpdateBy
            })
            .ToListAsync(ct);
        return Ok(ApiResponse<List<ProductTranslationDto>>.Ok(items));
    }

    [HttpPut("{id}/translations/{languageCode}")]
    public async Task<IActionResult> UpsertTranslation(
        string id, string languageCode, [FromBody] UpsertProductTranslationRequest req, CancellationToken ct = default)
    {
        // Solo los ocho idiomas de la aplicacion que no son ingles: el ingles es la descripcion del producto.
        var lang = languageCode.Trim().ToLowerInvariant();
        if (!IdiomasDeProducto.Traducibles.Contains(lang))
            return BadRequest(ApiResponse<object>.Fail("INVALID_LANG",
                $"Language must be one of: {string.Join(", ", IdiomasDeProducto.Traducibles)}."));

        if (!await _db.Products.AsNoTracking().AnyAsync(p => p.Id == id && !p.IsDeleted, ct))
            return NotFound(ApiResponse<object>.Fail("PRODUCT_NOT_FOUND", $"Product '{id}' not found."));

        var html = string.IsNullOrWhiteSpace(req.Description) ? string.Empty : _sanitizer.Sanitize(req.Description);
        if (string.IsNullOrWhiteSpace(html))
            return BadRequest(ApiResponse<object>.Fail("EMPTY_DESCRIPTION",
                "Description is required. Delete the translation to fall back to English."));

        var actor = User.Identity?.Name ?? "admin";
        var now   = HoraNuevaYork.Ahora;
        var fila  = await _db.ProductTranslations.FirstOrDefaultAsync(t => t.ProductId == id && t.LanguageCode == lang, ct);
        if (fila is null)
        {
            fila = new ProductTranslation
            {
                ProductId = id, LanguageCode = lang, Description = html,
                CreationDate = now, CreatedBy = actor, LastUpdateDate = now, LastUpdateBy = actor
            };
            _db.ProductTranslations.Add(fila);
        }
        else
        {
            fila.Description    = html;
            fila.LastUpdateDate = now;
            fila.LastUpdateBy   = actor;
        }
        await _db.SaveChangesAsync(ct);
        await OlvidarTraduccionesDelAltaAsync(ct);
        return Ok(ApiResponse<ProductTranslationDto>.Ok(new ProductTranslationDto
        {
            LanguageCode = lang, Description = html, LastUpdateDate = now, LastUpdateBy = actor
        }, "Translation saved."));
    }

    [HttpDelete("{id}/translations/{languageCode}")]
    public async Task<IActionResult> DeleteTranslation(string id, string languageCode, CancellationToken ct = default)
    {
        var lang = languageCode.Trim().ToLowerInvariant();
        var fila = await _db.ProductTranslations.FirstOrDefaultAsync(t => t.ProductId == id && t.LanguageCode == lang, ct);
        if (fila is null)
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", "Translation not found."));

        _db.ProductTranslations.Remove(fila);
        await _db.SaveChangesAsync(ct);
        await OlvidarTraduccionesDelAltaAsync(ct);
        return Ok(ApiResponse<object>.Ok(new { id, languageCode = lang }, "Translation removed."));
    }

    /// <summary>El alta guarda las traducciones en cache una hora: al cambiarlas se borra para que salgan ya.</summary>
    private async Task OlvidarTraduccionesDelAltaAsync(CancellationToken ct)
    {
        try { await _cache.RemoveAsync(CacheKeys.SignupProductTranslations, ct); }
        catch { /* si la cache no responde, la entrada vence sola (1 h) */ }
    }
}
