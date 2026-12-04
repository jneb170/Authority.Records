using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class AgencyModuleEntityConfiguration : IEntityTypeConfiguration<AgencyModule>
{
    public void Configure(EntityTypeBuilder<AgencyModule> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ModuleKey)
            .HasMaxLength(AgencyModule.ModuleKeyMaxLength)
            .IsRequired();

        builder.Property(x => x.LimitedToUnits)
            .HasMaxLength(AgencyModule.LimitedToUnitsMaxLength);
        builder.Ignore(x => x.LimitedToUnitIds);

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        // One row per module per agency.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.ModuleKey })
            .IsUnique();
    }
}
