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

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        builder.Ignore(x => x.IsCustomized);

        // One row per role per agency.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.RoleName })
            .IsUnique();
    }
}
