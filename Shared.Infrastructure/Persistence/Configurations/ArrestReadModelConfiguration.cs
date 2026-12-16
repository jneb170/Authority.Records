using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class ArrestReadModelConfiguration : IEntityTypeConfiguration<ArrestReadModel>
{
    public void Configure(EntityTypeBuilder<ArrestReadModel> builder)
    {
        builder.ToTable("ArrestReadModels");

        builder.HasKey(x => x.Id);

        // A sync saves only the columns that differ from the row as it read it. With the version as a concurrency
        // token, that save applies only to the row it read: written onto a row another sync wrote in between, it would
        // leave the newer version beside older content. The sync runs again instead (RecordReadModelSync).
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.Status).IsRequired().HasMaxLength(50);
        builder.Property(x => x.ArrestNum).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.NameId);
        builder.HasIndex(x => x.PrimaryIncidentId);
        // Roadmap 1.14 (A3): the search sends every term of digits to each index as a record number.
        builder.HasIndex(x => new { x.JurisdictionId, x.RecordNumber });
    }
}
