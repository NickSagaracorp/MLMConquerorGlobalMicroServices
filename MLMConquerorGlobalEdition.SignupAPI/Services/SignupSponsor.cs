using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.Repository.Seeders;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.SignupAPI.Services;

/// <summary>
/// La UNICA regla de quien puede patrocinar un alta, para la fase 1 (ambassador y cliente) y para
/// <c>validate-sponsor</c>: un miembro ACTIVO, encontrado por su sitio replicado o por su MemberId (los
/// enlaces de referido usan los dos). Antes validate-sponsor no miraba el estado y la pantalla mostraba
/// patrocinadores que la fase 1 rechazaba despues con SPONSOR_NOT_FOUND.
///
/// Sin patrocinador (sin slug, vacio o en blanco) el alta se asigna al MIEMBRO CORPORATIVO (decision de Nick),
/// nunca a una raiz nueva de los arboles. El corporativo es el de <see cref="CorporateMemberParameterKey"/> en
/// GlobalParameters (Admin, Global Parameters) y, si no esta, la raiz que siembra RootAmbassadorSeeder
/// (<see cref="DefaultCorporateMemberId"/>, "MWR Life" en la base). Tiene que existir y estar activo: si no,
/// el alta falla cerrada con <see cref="CorporateSponsorNotConfiguredCode"/>.
/// </summary>
public static class SignupSponsor
{
    /// <summary>Clave de GlobalParameters con el MemberId del miembro corporativo.</summary>
    public const string CorporateMemberParameterKey = "Signup.CorporateSponsorMemberId";

    /// <summary>El corporativo por defecto: la raiz que siembra RootAmbassadorSeeder.</summary>
    public const string DefaultCorporateMemberId = RootAmbassadorSeeder.RootMemberCode;

    /// <summary>No hay miembro corporativo activo al que asignar un alta sin patrocinador. 503.</summary>
    public const string CorporateSponsorNotConfiguredCode = "CORPORATE_SPONSOR_NOT_CONFIGURED";

    public const string SponsorNotFoundCode = "SPONSOR_NOT_FOUND";

    /// <summary>Los miembros que pueden patrocinar con esta referencia (sitio replicado o MemberId), solo activos.</summary>
    public static IQueryable<MemberProfile> Eligible(AppDbContext db, string reference) =>
        db.MemberProfiles.AsNoTracking()
            .Where(x => (x.ReplicateSiteSlug == reference || x.MemberId == reference)
                     && x.Status == MemberAccountStatus.Active);

    /// <summary>
    /// El MemberId del patrocinador del alta: el de la referencia (activo) o, sin referencia, el corporativo.
    /// </summary>
    public static async Task<Result<string>> ResolveAsync(AppDbContext db, string? reference, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var sponsor = await Eligible(db, reference.Trim()).Select(x => x.MemberId).FirstOrDefaultAsync(ct);
            return sponsor is null
                ? Result<string>.Failure(SponsorNotFoundCode, $"Sponsor site '{reference}' not found or inactive.")
                : Result<string>.Success(sponsor);
        }

        var configured = await db.GlobalParameters.AsNoTracking()
            .Where(p => p.Key == CorporateMemberParameterKey)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(ct);
        var corporateId = string.IsNullOrWhiteSpace(configured) ? DefaultCorporateMemberId : configured.Trim();

        var active = await db.MemberProfiles.AsNoTracking()
            .AnyAsync(m => m.MemberId == corporateId && m.Status == MemberAccountStatus.Active, ct);
        return active
            ? Result<string>.Success(corporateId)
            : Result<string>.Failure(CorporateSponsorNotConfiguredCode,
                "The signup could not be completed right now. Please use your sponsor's link or contact support.");
    }
}
