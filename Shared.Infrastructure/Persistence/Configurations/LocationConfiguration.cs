using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 20000);

        builder.HasIndex(x => x.RecordNumber).IsUnique();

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

        // Roadmap 1.12: what the location is, and the fields its kinds brought. Codes, not picklist ids, on a record shared by
        // agencies with different picklists. The defaults are for the rows from before the columns, and for a version of the
        // program that does not know them.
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

        // The match keys (D31): derived, so nullable; LocationMatchKeysBackfill fills those of rows from before them.
        builder.Property(x => x.StreetKey).HasMaxLength(LocationMatchKeys.MaxLength);
        builder.Property(x => x.CrossStreetKey).HasMaxLength(LocationMatchKeys.MaxLength);
        builder.Property(x => x.CityKey).HasMaxLength(LocationMatchKeys.MaxLength);
        builder.Property(x => x.UnitKey).HasMaxLength(LocationMatchKeys.MaxLength);

        builder.HasMany(x => x.PlaceNames).WithOne().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(nameof(Location.PlaceNames)).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.AllPlaceNames);

        // Indexes for common search patterns — all keyed on JurisdictionId for multi-tenant isolation
        builder.HasIndex(x => new { x.JurisdictionId, x.City });
        builder.HasIndex(x => new { x.JurisdictionId, x.StreetAddress });
        builder.HasIndex(x => new { x.JurisdictionId, x.CommonPlaceName });
        builder.HasIndex(x => new { x.JurisdictionId, x.Zip });
        builder.HasIndex(x => new { x.JurisdictionId, x.StateId });
        // Duplicate matching looks a street up by its key, an intersection's streets in either order.
        builder.HasIndex(x => new { x.JurisdictionId, x.StreetKey, x.StreetNumberValue });
        builder.HasIndex(x => new { x.JurisdictionId, x.CrossStreetKey });
    }
}

/// <summary>
/// The names a location is known by (roadmap 1.12, D6). A child of the shared location with no filter of its own beyond the
/// jurisdiction's: read it through the location, or joined to the location read model, whose filters then apply. One row for
/// each place in the order, so a save that did not load the names first is refused rather than writing a second list.
/// </summary>
internal sealed class LocationPlaceNameConfiguration : IEntityTypeConfiguration<LocationPlaceName>
{
    public void Configure(EntityTypeBuilder<LocationPlaceName> builder)
    {
        builder.ToTable("LocationPlaceNames");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(LocationPlaceName.NameMaxLength).IsRequired();

        builder.Property(x => x.NameKey).HasMaxLength(LocationMatchKeys.MaxLength);

        builder.HasIndex(x => new { x.LocationId, x.SortOrder }).IsUnique();
        // The search box looks for a word anywhere in a place's names (1.14 D7); the index serves equality too.
        builder.HasIndex(x => x.NameKey).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}
