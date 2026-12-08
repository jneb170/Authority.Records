using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The agency's evidence storage locations (roadmap 1.11, D10): a tree, codes unique in the agency.</summary>
internal sealed class EvidenceStorageLocationConfiguration : IEntityTypeConfiguration<EvidenceStorageLocation>
{
    public void Configure(EntityTypeBuilder<EvidenceStorageLocation> builder)
    {
        builder.ToTable("EvidenceStorageLocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Code).HasMaxLength(EvidenceStorageLocation.CodeMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(EvidenceStorageLocation.NameMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Address).HasMaxLength(EvidenceStorageLocation.AddressMaxLength);
        builder.Property(x => x.Path).HasMaxLength(EvidenceStorageLocation.PathMaxLength).IsRequired();
        builder.Property(x => x.RowVersion).IsConcurrencyToken();
        builder.Ignore(x => x.Depth);
        builder.Ignore(x => x.LabelBarcode);

        // A code names one location of the agency for ever, active or not: an old label must never scan as another place.
        // Codes are stored upper-cased, so the index is unique in any letter case.
        builder.HasIndex(x => new { x.AgencyId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.ParentId });
        builder.HasIndex(x => x.Path);
    }
}
