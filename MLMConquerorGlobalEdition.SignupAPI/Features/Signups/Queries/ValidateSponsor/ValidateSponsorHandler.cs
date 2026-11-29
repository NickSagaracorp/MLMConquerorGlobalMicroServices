using MediatR;
using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;
using MLMConquerorGlobalEdition.SignupAPI.DTOs;
using MLMConquerorGlobalEdition.SignupAPI.Services;

namespace MLMConquerorGlobalEdition.SignupAPI.Features.Signups.Queries.ValidateSponsor;

public class ValidateSponsorHandler : IRequestHandler<ValidateSponsorQuery, Result<SponsorInfoResponse>>
{
    private readonly AppDbContext _db;

    public ValidateSponsorHandler(AppDbContext db) => _db = db;

    public async Task<Result<SponsorInfoResponse>> Handle(ValidateSponsorQuery query, CancellationToken ct)
    {
        // La misma regla que la fase 1 (SignupSponsor): solo un patrocinador ACTIVO. Antes no se miraba el
        // estado y la pantalla mostraba patrocinadores que la fase 1 rechazaba después.
        var sponsor = await SignupSponsor.Eligible(_db, query.SponsorMemberId).FirstOrDefaultAsync(ct);

        if (sponsor is null)
            return Result<SponsorInfoResponse>.Failure(
                SignupSponsor.SponsorNotFoundCode, $"Sponsor '{query.SponsorMemberId}' not found or inactive.");

        var fullName = $"{sponsor.FirstName} {sponsor.LastName}".Trim();
        var displayName = sponsor.ShowBusinessName && !string.IsNullOrWhiteSpace(sponsor.BusinessName)
            ? sponsor.BusinessName
            : fullName;

        return Result<SponsorInfoResponse>.Success(new SponsorInfoResponse
        {
            MemberId = sponsor.MemberId,
            FullName = fullName,
            DisplayName = displayName,
            ReplicateSiteSlug = sponsor.ReplicateSiteSlug
        });
    }
}
