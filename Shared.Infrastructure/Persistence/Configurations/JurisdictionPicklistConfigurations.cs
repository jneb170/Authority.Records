using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>A region's published picklists (roadmap 3.11, D31).</summary>
internal sealed class JurisdictionPicklistConfiguration : IEntityTypeConfiguration<JurisdictionPicklist>
{
    public void Configure(EntityTypeBuilder<JurisdictionPicklist> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PicklistType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.JurisdictionPicklistId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);

        // One list of a kind in each jurisdiction, one it stopped publishing (soft-deleted) included.
        builder.HasIndex(x => new { x.JurisdictionId, x.PicklistType }).IsUnique();
    }
}

internal sealed class JurisdictionPicklistItemConfiguration : IEntityTypeConfiguration<JurisdictionPicklistItem>
{
    public void Configure(EntityTypeBuilder<JurisdictionPicklistItem> builder)
    {
        builder.ToTable("JurisdictionPicklistItems");
        builder.HasKey(x => x.Id);
        // The list gives its items their ids, so a new one reached through the list is still an insert.
        builder.Property(x => x.Id).ValueGeneratedNever();
        // As wide as an agency's item (PicklistItemConfiguration), which it is copied into.
        builder.Property(x => x.Value).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Label).HasMaxLength(200).IsRequired();

        builder.HasIndex(x => new { x.JurisdictionPicklistId, x.Value }).IsUnique();
    }
}

internal sealed class JurisdictionPicklistCopyConfiguration : IEntityTypeConfiguration<JurisdictionPicklistCopy>
{
    public void Configure(EntityTypeBuilder<JurisdictionPicklistCopy> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PicklistType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.GivenLabel).HasMaxLength(200);
        builder.Property(x => x.OwnLabel).HasMaxLength(200);
        builder.Property(x => x.RowVersion).IsConcurrencyToken();

        builder.HasOne<PicklistItem>().WithMany().HasForeignKey(x => x.PicklistItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.PicklistItemId).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.PicklistType, x.AgencyId });
    }
}
