using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class AgencyRoleSettingConfiguration : IEntityTypeConfiguration<AgencyRoleSetting>
{
    public void Configure(EntityTypeBuilder<AgencyRoleSetting> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RoleName)
            .HasMaxLength(AgencyRole.KeyMaxLength)
            .IsRequired();

        builder.Property(x => x.Key)
            .HasMaxLength(100)
            .IsRequired();

        // As long as an agency's value of the same setting.
        builder.Property(x => x.Value)
            .HasMaxLength(ConfigurationKeys.MaxValueLength)
            .IsRequired();

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        // One value a setting for each role of an agency, a reset (soft-deleted) one included.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RoleName, x.Key })
            .IsUnique();
    }
}
