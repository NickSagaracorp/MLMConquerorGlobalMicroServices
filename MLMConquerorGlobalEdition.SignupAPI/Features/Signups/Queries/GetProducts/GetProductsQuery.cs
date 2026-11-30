using MediatR;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.GetProducts;

/// <param name="CountryIso2">
/// Optional 2-letter ISO country code. When provided, only products mapped to that
/// country are returned. When omitted (or the country has no mappings), all active
/// JoinPageMembership products are returned.
/// </param>
/// <param name="Idioma">
/// Idioma de la pagina (es, ko-KR...). La descripcion de cada producto sale en ese idioma si tiene traduccion
/// (ProductTranslations); si no, o si es ingles, la del producto.
/// </param>
public record GetProductsQuery(string? CountryIso2 = null, string? Idioma = null)
    : IRequest<Result<IEnumerable<ProductDto>>>;
