using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The shortcuts each user set for themselves (roadmap 5.3): one row per user, agency and action.</summary>
public sealed class UserHotkeyOverrideConfiguration : IEntityTypeConfiguration<UserHotkeyOverride>
{
    public void Configure(EntityTypeBuilder<UserHotkeyOverride> builder)
    {
        builder.ToTable("UserHotkeyOverrides");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Action).HasMaxLength(16).IsRequired();
        builder.Property(x => x.Binding).HasMaxLength(40).IsRequired();
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.Action }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
