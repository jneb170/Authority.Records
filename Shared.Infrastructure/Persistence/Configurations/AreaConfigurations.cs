using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>An agency's area layers (roadmap 1.12, D14).</summary>
internal sealed class AreaLayerConfiguration : IEntityTypeConfiguration<AreaLayer>
{
    public void Configure(EntityTypeBuilder<AreaLayer> builder)
    {
        builder.ToTable("AreaLayers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(AreaLayer.NameMaxLength).IsRequired();
        builder.Property(x => x.FoldedName).HasMaxLength(AreaLayer.FoldedNameMaxLength).IsRequired();
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.ParentLayerId).OnDelete(DeleteBehavior.Restrict);

        // The refusal's guard against two people adding one name at a moment.
        builder.HasIndex(x => new { x.AgencyId, x.FoldedName }).IsUnique();
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
    }
}

/// <summary>A layer's boundary versions. No area is read with one: a city's shapes are megabytes.</summary>
internal sealed class AreaLayerVersionConfiguration : IEntityTypeConfiguration<AreaLayerVersion>
{
    public void Configure(EntityTypeBuilder<AreaLayerVersion> builder)
    {
        builder.ToTable("AreaLayerVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Format).HasMaxLength(20).IsRequired();
        builder.Property(x => x.FileName).HasMaxLength(AreaLayerVersion.FileNameMaxLength).IsRequired();
        builder.Property(x => x.FileSha256).HasMaxLength(64).IsRequired();
        builder.Ignore(x => x.Counts);
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.LayerId, x.EffectiveOn });
        builder.HasIndex(x => x.AgencyId);

        // A draft's deletion takes its areas with it, in the database.
        builder.HasMany(x => x.Areas).WithOne().HasForeignKey(a => a.VersionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Areas).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(x => x.AddressRanges).WithOne().HasForeignKey(r => r.VersionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.AddressRanges).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
    }
}

/// <summary>The areas of a version: the shape as GeoJSON text beside the box by which the areas that may hold a point are found (D15).</summary>
internal sealed class AreaConfiguration : IEntityTypeConfiguration<Area>
{
    public void Configure(EntityTypeBuilder<Area> builder)
    {
        builder.ToTable("Areas");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Code).HasMaxLength(Area.CodeMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(Area.NameMaxLength).IsRequired();
        builder.Property(x => x.ParentCode).HasMaxLength(Area.CodeMaxLength);
        builder.HasIndex(x => new { x.VersionId, x.Code }).IsUnique();
    }
}

/// <summary>The street numbers in a version's areas, found by the street's match key as a location's is (D16, D31).</summary>
internal sealed class AreaAddressRangeConfiguration : IEntityTypeConfiguration<AreaAddressRange>
{
    public void Configure(EntityTypeBuilder<AreaAddressRange> builder)
    {
        builder.ToTable("AreaAddressRanges");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.PreDirection).HasMaxLength(AreaAddressRange.StreetPartMaxLength);
        builder.Property(x => x.StreetName).HasMaxLength(AreaAddressRange.StreetNameMaxLength).IsRequired();
        builder.Property(x => x.StreetType).HasMaxLength(AreaAddressRange.StreetPartMaxLength);
        builder.Property(x => x.PostDirection).HasMaxLength(AreaAddressRange.StreetPartMaxLength);
        builder.Property(x => x.StreetKey).HasMaxLength(LocationMatchKeys.MaxLength).IsRequired();
        builder.Property(x => x.Side).HasMaxLength(4).IsRequired();
        builder.Property(x => x.City).HasMaxLength(AreaAddressRange.CityMaxLength);
        builder.Property(x => x.CityKey).HasMaxLength(LocationMatchKeys.MaxLength);
        builder.Property(x => x.Zip).HasMaxLength(AreaAddressRange.ZipLength);
        builder.Property(x => x.AreaCode).HasMaxLength(Area.CodeMaxLength).IsRequired();
        builder.HasIndex(x => new { x.VersionId, x.StreetKey, x.FromNumber });
    }
}

/// <summary>Which area of a layer a location is in (D18): one row for each layer and location.</summary>
internal sealed class LocationAreaAssignmentConfiguration : IEntityTypeConfiguration<LocationAreaAssignment>
{
    public void Configure(EntityTypeBuilder<LocationAreaAssignment> builder)
    {
        builder.ToTable("LocationAreaAssignments");
        builder.HasKey(x => new { x.LayerId, x.LocationId });
        builder.Property(x => x.Method).HasMaxLength(20).IsRequired();
        builder.Property(x => x.AreaCode).HasMaxLength(Area.CodeMaxLength);
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AreaLayerVersion>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>The saved locations whose areas are to be worked out again.</summary>
internal sealed class AreaWorkQueueConfiguration : IEntityTypeConfiguration<AreaWorkQueueEntry>
{
    public void Configure(EntityTypeBuilder<AreaWorkQueueEntry> builder)
    {
        builder.ToTable("AreaWorkQueue");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasIndex(x => new { x.JurisdictionId, x.QueuedAtUtc });
    }
}

/// <summary>
/// The area of a layer a report is in (D19): one row for each report and layer. The report and the location are named with no foreign key, as
/// an involvement names its report: the owner is one of four tables, and what a stamp was placed by is a fact about the past.
/// </summary>
internal sealed class ReportAreaStampConfiguration : IEntityTypeConfiguration<ReportAreaStamp>
{
    public void Configure(EntityTypeBuilder<ReportAreaStamp> builder)
    {
        builder.ToTable("ReportAreaStamps");
        builder.HasKey(x => new { x.OwnerId, x.LayerId });
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Method).HasMaxLength(20).IsRequired();
        builder.Property(x => x.AreaCode).HasMaxLength(Area.CodeMaxLength);
        builder.Property(x => x.AreaName).HasMaxLength(Area.NameMaxLength);
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AreaLayerVersion>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Restrict);
        // A re-derive's days, and a corrected location's reports.
        builder.HasIndex(x => new { x.LayerId, x.EventDate });
        builder.HasIndex(x => x.LocationId);
    }
}

/// <summary>What a stamp said before a re-derive changed it (D22).</summary>
internal sealed class ReportAreaStampHistoryConfiguration : IEntityTypeConfiguration<ReportAreaStampHistory>
{
    public void Configure(EntityTypeBuilder<ReportAreaStampHistory> builder)
    {
        builder.ToTable("ReportAreaStampHistory");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Method).HasMaxLength(20).IsRequired();
        builder.Property(x => x.AreaCode).HasMaxLength(Area.CodeMaxLength);
        builder.Property(x => x.AreaName).HasMaxLength(Area.NameMaxLength);
        builder.HasOne<AreaStampRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AreaLayerVersion>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.OwnerId, x.LayerId });
    }
}

/// <summary>The passes that stamped an agency's reports (D21, D22).</summary>
internal sealed class AreaStampRunConfiguration : IEntityTypeConfiguration<AreaStampRun>
{
    public void Configure(EntityTypeBuilder<AreaStampRun> builder)
    {
        builder.ToTable("AreaStampRuns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Reason).HasMaxLength(AreaStampRun.ReasonMaxLength);
        builder.HasOne<AreaLayer>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
        // At most one re-derive of a layer waits or is under way, whoever asks at the same moment.
        builder.HasIndex(x => x.LayerId).IsUnique().HasDatabaseName("IX_AreaStampRuns_OneWaiting").HasFilter("\"CompletedAtUtc\" IS NULL");
        builder.HasIndex(x => new { x.LayerId, x.RequestedAtUtc });
        builder.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
    }
}
