using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class CitationReadModelConfiguration : IEntityTypeConfiguration<CitationReadModel>
{
    public void Configure(EntityTypeBuilder<CitationReadModel> builder)
    {
        builder.ToTable("CitationReadModels");

        builder.HasKey(x => x.Id);

        // A sync saves only the columns that differ from the row as it read it. With the version as a concurrency
        // token, that save applies only to the row it read: written onto a row another sync wrote in between, it would
        // leave the newer version beside older content. The sync runs again instead (RecordReadModelSync).
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.Description).IsRequired();
        builder.Property(x => x.CitationNum).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
        builder.Property(x => x.CourtAppearanceTimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.IsIssued);
        builder.HasIndex(x => x.UpdatedAtUtc);
        // Roadmap 1.14 (A3): the search sends every term of digits to each index as a record number.
        builder.HasIndex(x => new { x.JurisdictionId, x.RecordNumber });
    }
}
