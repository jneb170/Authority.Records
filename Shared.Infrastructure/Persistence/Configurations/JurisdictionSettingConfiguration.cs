using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class JurisdictionSettingConfiguration : IEntityTypeConfiguration<JurisdictionSetting>
{
    public void Configure(EntityTypeBuilder<JurisdictionSetting> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Key)
            .HasMaxLength(100)
            .IsRequired();

        // As long as an agency's value of the same setting.
        builder.Property(x => x.Value)
            .HasMaxLength(ConfigurationKeys.MaxValueLength)
            .IsRequired();

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        // One value a setting in each jurisdiction, a reset (soft-deleted) one included.
        builder.HasIndex(x => new { x.JurisdictionId, x.Key })
            .IsUnique();
    }
}
