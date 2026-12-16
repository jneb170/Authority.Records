using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class IncidentReadModelConfiguration : IEntityTypeConfiguration<IncidentReadModel>
{
    public void Configure(EntityTypeBuilder<IncidentReadModel> builder)
    {
        builder.ToTable("IncidentReadModels");

        builder.HasKey(x => x.Id);

        // A sync saves only the columns that differ from the row as it read it. With the version as a concurrency
        // token, that save applies only to the row it read: written onto a row another sync wrote in between, it would
        // leave the newer version beside older content. The sync runs again instead (RecordReadModelSync).
        builder.Property(x => x.ContentVersion).IsConcurrencyToken();

        builder.Property(x => x.Description).IsRequired();
        builder.Property(x => x.CFSNum).HasMaxLength(30).IsRequired().HasDefaultValue(string.Empty);
        builder.Property(x => x.LocalNum).HasMaxLength(30).IsRequired().HasDefaultValue(string.Empty);
        builder.Property(x => x.Status).IsRequired().HasMaxLength(50);

        builder.Property(x => x.VoidReason).HasMaxLength(Incident.VoidReasonMaxLength).IsRequired(false);
        builder.Property(x => x.ReopenReason).HasMaxLength(Incident.ReopenReasonMaxLength).IsRequired(false);
        builder.Property(x => x.PreviousIncidentNum).IsRequired(false);
        builder.Property(x => x.NumberCorrectionReason).HasMaxLength(IncidentNumberCorrectionRules.ReasonMaxLength).IsRequired(false);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.Status);
        // Roadmap 1.14 (A3): the search sends every term of digits to each index as a record number.
        builder.HasIndex(x => new { x.JurisdictionId, x.RecordNumber });

        // Roadmap 1.1: the list's review filter reads this.
        builder.Property(x => x.ReviewStatus)
               .HasMaxLength(Modules.Records.Domain.Common.ReviewStatuses.MaxLength)
               .IsRequired()
               .HasDefaultValue(Modules.Records.Domain.Common.ReviewStatuses.NotRequired);
        builder.HasIndex(x => x.UpdatedAtUtc);

        builder.Property(x => x.OccurredOn)
               .IsRequired(false);

        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
    }
}
