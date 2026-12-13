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
            .HasMaxLength(AgencyRole.KeyMaxLength) // AspNetRoles.Name
            .IsRequired();

        // Roles as data (roadmap 1.3R PR 3a). Every row stored before is a default role's: the constant default fills them at
        // once on PostgreSQL, and the previous image, which never writes the column, inserts default roles. The other columns
        // are nullable, and the previous image ignores them and, by its filter on the default keys, every custom row.
        builder.Property(x => x.Kind)
            .HasConversion<string>()
            .HasMaxLength(16)
            .HasDefaultValue(AgencyRoleKind.Default)
            .IsRequired();
        builder.Property(x => x.DisplayName)
            .HasMaxLength(AgencyRole.DisplayNameMaxLength);
        builder.Property(x => x.Description)
            .HasMaxLength(AgencyRole.DescriptionMaxLength);
        builder.Property(x => x.BasedOn)
            .HasMaxLength(AgencyRole.KeyMaxLength);
        builder.Property(x => x.DefaultsSeen)
            .HasMaxLength(AgencyRole.PermissionsMaxLength);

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
        builder.Ignore(x => x.IsCustom);
        builder.Ignore(x => x.IsRetired);
        builder.Ignore(x => x.DefaultsSeenGrants);

        // One row per role per agency.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RoleName })
            .IsUnique();
    }
}
