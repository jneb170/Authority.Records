using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class LocationReadModelConfiguration : IEntityTypeConfiguration<LocationReadModel>
{
    public void Configure(EntityTypeBuilder<LocationReadModel> builder)
    {
        builder.ToTable("LocationReadModels");

        builder.HasKey(x => x.Id);

        // A sync saves only the columns that differ from the row as it read it. With the version as a concurrency
        // token, that save applies only to the row it read: written onto a row another sync wrote in between, it would
        // leave the newer version beside older content. The sync runs again instead (RecordReadModelSync).
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.StreetAddress).HasMaxLength(200).IsRequired();
        builder.Property(x => x.City).HasMaxLength(100).IsRequired();
        builder.Property(x => x.StreetNumber).HasMaxLength(20).IsRequired(false);
        builder.Property(x => x.PreDirectionId).IsRequired(false);
        builder.Property(x => x.StreetTypeId).IsRequired(false);
        builder.Property(x => x.PostDirectionId).IsRequired(false);
        builder.Property(x => x.StateId).IsRequired(false);
        builder.Property(x => x.CountryId).IsRequired(false);
        builder.Property(x => x.Zip).HasMaxLength(10).IsRequired(false);
        builder.Property(x => x.AptSuite).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.Coordinates).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.CommonPlaceName).HasMaxLength(250).IsRequired(false);
        builder.Property(x => x.Comments).HasMaxLength(500).IsRequired(false);
        builder.Property(x => x.Address).HasMaxLength(500).IsRequired(false);

        // Indexes for common search/filter patterns
        builder.HasIndex(x => new { x.JurisdictionId, x.City });
        builder.HasIndex(x => new { x.JurisdictionId, x.StreetAddress });
        builder.HasIndex(x => new { x.JurisdictionId, x.CommonPlaceName });
        builder.HasIndex(x => new { x.JurisdictionId, x.Zip });
        builder.HasIndex(x => new { x.JurisdictionId, x.StateId });
    }
}
