using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;

namespace MLMConquerorGlobalEdition.Repository.Configurations.Commission;

/// <summary>
/// Clave agrupada (miembro, dia): los 45 dias de un miembro salen en una sola lectura por rango de la clave. En SQL
/// Server la tabla esta particionada por dia (lo arma la migracion FotoDiariaDePuntos), asi que reescribir un dia o
/// sacar el mas viejo es vaciar una particion, no borrar un millon de filas.
/// </summary>
public class DailyPointsSnapshotConfiguration : IEntityTypeConfiguration<DailyPointsSnapshot>
{
    public void Configure(EntityTypeBuilder<DailyPointsSnapshot> builder)
    {
        builder.ToTable("DailyPointsSnapshots");
        builder.HasKey(x => new { x.MemberId, x.SnapshotDate });
        builder.Property(x => x.SnapshotDate).HasColumnType("date");
        builder.Property(x => x.MemberId).IsRequired().HasMaxLength(20);
        builder.Property(x => x.ResidualAmount).HasPrecision(19, 4);
        builder.Property(x => x.EnrollmentSponsorId).HasMaxLength(20);
        builder.Property(x => x.DualUplineId).HasMaxLength(20);
        builder.Property(x => x.DualSide).HasConversion<byte>();
        builder.Property(x => x.CurrentWeekIncomeGrowth).HasPrecision(19, 4);
        builder.Property(x => x.CurrentMonthIncomeGrowth).HasPrecision(19, 4);
        builder.Property(x => x.CurrentYearIncomeGrowth).HasPrecision(19, 4);
    }
}
