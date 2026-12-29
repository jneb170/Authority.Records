using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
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
        // Until 1.12 PR 11 drops it, the table also has the column Coordinates, which only older versions of the program read and write.
        builder.Property(x => x.LegacyCoordinatesText).HasMaxLength(100).IsRequired(false);
        builder.Property(x => x.CommonPlaceName).HasMaxLength(250).IsRequired(false);
        builder.Property(x => x.Comments).HasMaxLength(500).IsRequired(false);
        builder.Property(x => x.Address).HasMaxLength(500).IsRequired(false);

        // Roadmap 1.12, as on the record.
        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired().HasDefaultValue(LocationKinds.Address);
        builder.Property(x => x.CrossStreetName).HasMaxLength(LocationRules.CrossStreetNameMaxLength);
        builder.Property(x => x.UnitType).HasMaxLength(10);
        builder.Property(x => x.County).HasMaxLength(LocationRules.CountyMaxLength);
        builder.Property(x => x.PlaceDescription).HasMaxLength(LocationRules.PlaceDescriptionMaxLength);
        builder.Property(x => x.PremiseTypeCode).HasMaxLength(2);
        builder.Property(x => x.VerificationStatus).HasMaxLength(20).IsRequired().HasDefaultValue(LocationVerificationStatuses.Unverified);

        // The point (D4): the numbers, and what they came from.
        builder.Property(x => x.CoordinateSource).HasMaxLength(20);
        builder.Property(x => x.GeocodeQuality).HasMaxLength(20);
        builder.Property(x => x.CoordinatesUnreadable).IsRequired().HasDefaultValue(false);

        // The match keys (D31), as on the record.
        builder.Property(x => x.StreetKey).HasMaxLength(LocationMatchKeys.MaxLength);
        builder.Property(x => x.CrossStreetKey).HasMaxLength(LocationMatchKeys.MaxLength);

        // Indexes for common search/filter patterns
        builder.HasIndex(x => new { x.JurisdictionId, x.City });
        builder.HasIndex(x => new { x.JurisdictionId, x.StreetAddress });
        builder.HasIndex(x => new { x.JurisdictionId, x.CommonPlaceName });
        builder.HasIndex(x => new { x.JurisdictionId, x.Zip });
        builder.HasIndex(x => new { x.JurisdictionId, x.StateId });

        // Roadmap 1.14 (A3): the search sends every term of digits to each index as a record number, and matches a
        // five-digit word and a street number as prefixes. A plain B-tree serves LIKE 'x%' only under the C
        // collation (production's is ICU en-US); text_pattern_ops serves it under any.
        builder.HasIndex(x => new { x.JurisdictionId, x.RecordNumber });
        builder.HasIndex(x => x.Zip).HasOperators("text_pattern_ops");
        builder.HasIndex(x => x.StreetNumber).HasOperators("text_pattern_ops");

        // Roadmap 1.12 PR 4: the search box finds an intersection by a word of its second street too, so that branch of the
        // search has an index as the others do.
        builder.HasIndex(x => x.CrossStreetKey).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}
