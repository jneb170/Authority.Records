using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class PermissionConflictEntityConfiguration : IEntityTypeConfiguration<PermissionConflict>
{
    public void Configure(EntityTypeBuilder<PermissionConflict> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.First)
            .HasMaxLength(PermissionConflict.PermissionMaxLength)
            .IsRequired();
        builder.Property(x => x.Second)
            .HasMaxLength(PermissionConflict.PermissionMaxLength)
            .IsRequired();
        builder.Property(x => x.Mode)
            .HasMaxLength(PermissionConflict.ModeMaxLength)
            .IsRequired();

        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        // One row per pair per agency (the pair is stored in ordinal order, so either order is the same pair).
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.First, x.Second })
            .IsUnique();
    }
}
