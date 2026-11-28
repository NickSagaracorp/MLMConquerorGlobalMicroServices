using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MLMConquerorGlobalEdition.Domain.Entities.Rank;

namespace MLMConquerorGlobalEdition.Repository.Configurations;

public class MemberRankStreakConfiguration : IEntityTypeConfiguration<MemberRankStreak>
{
    public void Configure(EntityTypeBuilder<MemberRankStreak> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.MemberId).IsRequired().HasMaxLength(450);
        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.HasIndex(x => new { x.MemberId, x.RankDefinitionId }).IsUnique();
    }
}

public class MemberRankAchievementStateConfiguration : IEntityTypeConfiguration<MemberRankAchievementState>
{
    public void Configure(EntityTypeBuilder<MemberRankAchievementState> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.MemberId).IsRequired().HasMaxLength(450);
        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.HasIndex(x => x.MemberId).IsUnique();
    }
}
