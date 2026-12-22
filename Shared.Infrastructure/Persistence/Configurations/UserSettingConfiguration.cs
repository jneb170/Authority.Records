using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>What each person chose for themselves (roadmap 3.11, D25): one row a person and setting.</summary>
public sealed class UserSettingConfiguration : IEntityTypeConfiguration<UserSetting>
{
    public void Configure(EntityTypeBuilder<UserSetting> builder)
    {
        builder.ToTable("UserSettings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Key).HasMaxLength(100).IsRequired();
        // As long as an agency's value of the same setting.
        builder.Property(x => x.Value).HasMaxLength(ConfigurationKeys.MaxValueLength).IsRequired();
        builder.HasIndex(x => new { x.JurisdictionId, x.UserId, x.Key }).IsUnique();
    }
}
