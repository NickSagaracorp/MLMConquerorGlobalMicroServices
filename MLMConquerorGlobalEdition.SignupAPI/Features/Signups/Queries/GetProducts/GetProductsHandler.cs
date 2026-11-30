using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using ICacheService = MLMConquerorGlobalEdition.SharedKernel.Interfaces.ICacheService;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetProducts;

public class GetProductsHandler : IRequestHandler<GetProductsQuery, Result<IEnumerable<ProductDto>>>
{
    private readonly AppDbContext  _db;
    private readonly ICacheService _cache;

    private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

    public GetProductsHandler(AppDbContext db, ICacheService cache)
    {
        _db    = db;
        _cache = cache;
    }

    public async Task<Result<IEnumerable<ProductDto>>> Handle(GetProductsQuery query, CancellationToken ct)
    {
        var iso2 = query.CountryIso2?.Trim().ToUpperInvariant();
        // La misma clave que invalida el admin (CacheKeys.SignupProducts).
        var cacheKey = CacheKeys.SignupProducts(iso2);

        List<ProductDto>? cached = null;
        try
        {
            cached = await _cache.GetAsync<List<ProductDto>>(cacheKey, ct);
        }
        catch
        {
            // Cache unavailable — fall through to database
        }

        if (cached is not null)
            return Result<IEnumerable<ProductDto>>.Success(await TraducirAsync(cached, query.Idioma, ct));

        List<ProductDto> products;

        if (!string.IsNullOrEmpty(iso2))
        {
            // Resolve country → check for explicit product mappings
            var countryId = await _db.Countries
                .AsNoTracking()
                .Where(c => c.Iso2 == iso2)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(ct);

            if (countryId is not null)
            {
                var mappedProductIds = await _db.CountryProducts
                    .AsNoTracking()
                    .Where(cp => cp.CountryId == countryId && cp.IsActive)
                    .Select(cp => cp.ProductId)
                    .ToListAsync(ct);

                if (mappedProductIds.Count > 0)
                {
                    // Return only the products in the mapping
                    products = await _db.Products
                        .AsNoTracking()
                        .Where(p => mappedProductIds.Contains(p.Id) && p.IsActive && !p.IsDeleted)
                        .OrderBy(p => p.Name)
                        .Select(p => new ProductDto
                        {
                            Id                 = p.Id,
                            Name               = p.Name,
                            Description        = p.Description,
                            ImageUrl           = p.ImageUrl,
                            ThemeClass         = p.ThemeClass,
                            // Lo que se cobra hoy: alta + primera mensualidad (lo que suma SelectProducts).
                            Price              = p.SetupFee + p.MonthlyFee,
                            SetupFee           = p.SetupFee,
                            MonthlyFee         = p.MonthlyFee,
                            Sku                = p.OldSystemProductId > 0 ? p.OldSystemProductId.ToString() : null,
                            CorporateFee       = p.CorporateFee,
                            JoinPageMembership = p.JoinPageMembership,
                            MembershipLevelId  = p.MembershipLevelId
                        })
                        .ToListAsync(ct);

                    try { await _cache.SetAsync(cacheKey, products, Ttl, ct); } catch { /* cache write is best-effort */ }
                    return Result<IEnumerable<ProductDto>>.Success(await TraducirAsync(products, query.Idioma, ct));
                }
                // Country exists but has no mappings → fall through to default list
            }
        }

        // Default: all active products shown on the join page (membership plans + corporate fee)
        products = await _db.Products
            .AsNoTracking()
            .Where(p => p.IsActive && !p.IsDeleted && (p.JoinPageMembership || p.CorporateFee))
            .OrderBy(p => p.Name)
            .Select(p => new ProductDto
            {
                Id                 = p.Id,
                Name               = p.Name,
                Description        = p.Description,
                ImageUrl           = p.ImageUrl,
                ThemeClass         = p.ThemeClass,
                Price              = p.SetupFee + p.MonthlyFee,
                SetupFee           = p.SetupFee,
                MonthlyFee         = p.MonthlyFee,
                Sku                = p.OldSystemProductId > 0 ? p.OldSystemProductId.ToString() : null,
                CorporateFee       = p.CorporateFee,
                JoinPageMembership = p.JoinPageMembership,
                MembershipLevelId  = p.MembershipLevelId
            })
            .ToListAsync(ct);

        try { await _cache.SetAsync(cacheKey, products, Ttl, ct); } catch { /* cache write is best-effort */ }
        return Result<IEnumerable<ProductDto>>.Success(await TraducirAsync(products, query.Idioma, ct));
    }

    /// <summary>Una descripcion traducida, como se guarda en la cache.</summary>
    public sealed record DescripcionTraducida(string ProductId, string LanguageCode, string Description);

    /// <summary>
    /// La lista con la descripcion en el idioma pedido donde haya traduccion; donde no, la del producto (ingles).
    /// Devuelve COPIAS: la lista de entrada puede ser la de la cache y no se toca.
    /// </summary>
    private async Task<List<ProductDto>> TraducirAsync(List<ProductDto> productos, string? idioma, CancellationToken ct)
    {
        var lang = IdiomasDeProducto.Normalizar(idioma);
        if (lang is null || productos.Count == 0) return productos;

        var traducciones = await TraduccionesAsync(ct);
        var delIdioma = traducciones
            .Where(t => t.LanguageCode == lang && !string.IsNullOrWhiteSpace(t.Description))
            .ToDictionary(t => t.ProductId, t => t.Description);
        if (delIdioma.Count == 0) return productos;

        return productos.Select(p =>
        {
            var copia = Copiar(p);
            if (delIdioma.TryGetValue(p.Id, out var descripcion)) copia.Description = descripcion;
            return copia;
        }).ToList();
    }

    private async Task<List<DescripcionTraducida>> TraduccionesAsync(CancellationToken ct)
    {
        try
        {
            var enCache = await _cache.GetAsync<List<DescripcionTraducida>>(CacheKeys.SignupProductTranslations, ct);
            if (enCache is not null) return enCache;
        }
        catch { /* cache no disponible: a la base */ }

        var filas = await _db.ProductTranslations
            .AsNoTracking()
            .Select(t => new DescripcionTraducida(t.ProductId, t.LanguageCode, t.Description))
            .ToListAsync(ct);

        try { await _cache.SetAsync(CacheKeys.SignupProductTranslations, filas, Ttl, ct); } catch { /* best-effort */ }
        return filas;
    }

    private static ProductDto Copiar(ProductDto p) => new()
    {
        Id                 = p.Id,
        Name               = p.Name,
        Description        = p.Description,
        ImageUrl           = p.ImageUrl,
        ThemeClass         = p.ThemeClass,
        Price              = p.Price,
        SetupFee           = p.SetupFee,
        MonthlyFee         = p.MonthlyFee,
        Sku                = p.Sku,
        CorporateFee       = p.CorporateFee,
        JoinPageMembership = p.JoinPageMembership,
        MembershipLevelId  = p.MembershipLevelId
    };
}
