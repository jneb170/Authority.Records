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

        builder.Property(x => x.Description).IsRequired();
        builder.Property(x => x.CitationNum).HasMaxLength(50).IsRequired(false);
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
        builder.Property(x => x.CourtAppearanceTimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.IsIssued);
        builder.HasIndex(x => x.UpdatedAtUtc);
    }
}
