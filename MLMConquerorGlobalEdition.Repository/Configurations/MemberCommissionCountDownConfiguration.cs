using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;

namespace MLMConquerorGlobalEdition.Repository.Configurations;

/// <summary>
/// El contador del Fast Start Bonus se busca por <c>MemberId</c> (el UserId del patrocinador) en cada activacion de
/// un recluta Elite o Turbo (FastStartBonusService) y en su barrido. Sin indice la busqueda recorria la tabla entera
/// (solo habia indice en MemberId1, la sombra de la navegacion). Migracion IndiceContadoresPorMiembro.
/// </summary>
public class MemberCommissionCountDownConfiguration : IEntityTypeConfiguration<MemberCommissionCountDown>
{
    public void Configure(EntityTypeBuilder<MemberCommissionCountDown> builder)
    {
        builder.HasIndex(x => x.MemberId);
    }
}
