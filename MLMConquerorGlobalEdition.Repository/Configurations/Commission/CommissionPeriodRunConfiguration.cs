using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;

namespace MLMConquerorGlobalEdition.Repository.Configurations.Commission;

public class CommissionPeriodRunConfiguration : IEntityTypeConfiguration<CommissionPeriodRun>
{
    public void Configure(EntityTypeBuilder<CommissionPeriodRun> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Bonus).IsRequired().HasMaxLength(20);
        builder.Property(x => x.TotalAmount).HasPrecision(18, 4);
        builder.Property(x => x.CreatedBy).IsRequired().HasMaxLength(100);

        // Un periodo se marca una sola vez: si dos corridas se cruzan, la segunda falla al guardar.
        builder.HasIndex(x => new { x.Bonus, x.PeriodStart }).IsUnique();
    }
}
