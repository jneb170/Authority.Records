using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class AgencyRoleEntityConfiguration : IEntityTypeConfiguration<AgencyRole>
{
    public void Configure(EntityTypeBuilder<AgencyRole> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RoleName)
            .HasMaxLength(256) // AspNetRoles.Name
            .IsRequired();

        builder.Property(x => x.Permissions)
            .HasMaxLength(AgencyRole.PermissionsMaxLength);

        // The legacy basis (roadmap 1.3 PR 6, D26): null, or "Legacy". The previous image does not read it, and a legacy row
        // stores no list, so that image holds the role's default of its time, which is the legacy set.
        builder.Property(x => x.Basis)
            .HasMaxLength(AgencyRole.BasisMaxLength);

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        builder.Ignore(x => x.IsCustomized);
        builder.Ignore(x => x.IsLegacy);

        // One row per role per agency.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RoleName })
            .IsUnique();
    }
}
