using Microsoft.EntityFrameworkCore;
using MLMConquerorGlobalEdition.Domain.Entities.Member;
using MLMConquerorGlobalEdition.Domain.Entities.Tree;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SignupAPI.Services;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

/// <summary>
/// El miembro corporativo al que se asigna un alta sin patrocinador (decision de Nick). En la base es
/// ROOT001 (lo siembra RootAmbassadorSeeder); en las pruebas InMemory se siembra con esto.
/// </summary>
internal static class RaizCorporativaDePrueba
{
    public static string MemberId => SignupSponsor.DefaultCorporateMemberId;

    /// <summary>Siembra el miembro corporativo (activo y con su nodo) si no esta.</summary>
    public static void Sembrar(AppDbContext db, string? memberId = null, MemberAccountStatus estado = MemberAccountStatus.Active)
    {
        var id = memberId ?? MemberId;
        if (db.MemberProfiles.Local.Any(m => m.MemberId == id) || db.MemberProfiles.AsNoTracking().Any(m => m.MemberId == id))
            return;

        db.MemberProfiles.Add(new MemberProfile
        {
            UserId = Guid.NewGuid(), MemberId = id, FirstName = "Corporate", LastName = "Root", Email = "root@prueba.test",
            Country = "US", MemberType = MemberType.Ambassador, Status = estado, ReplicateSiteSlug = "corporate-" + id.ToLowerInvariant(),
            EnrollDate = new DateTime(2020, 1, 1), CreatedBy = "seed"
        });
        db.GenealogyTree.Add(new GenealogyEntity
        {
            MemberId = id, HierarchyPath = $"/{id}/", Node = HierarchyId.Parse("/9/"), Level = 0, CreatedBy = "seed"
        });
        db.SaveChanges();
    }
}
