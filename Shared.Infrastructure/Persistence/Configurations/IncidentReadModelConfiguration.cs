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

        builder.Property(x => x.Description).IsRequired();
        builder.Property(x => x.CFSNum).HasMaxLength(30).IsRequired().HasDefaultValue(string.Empty);
        builder.Property(x => x.LocalNum).HasMaxLength(30).IsRequired().HasDefaultValue(string.Empty);
        builder.Property(x => x.Status).IsRequired().HasMaxLength(50);

        builder.Property(x => x.VoidReason).HasMaxLength(Incident.VoidReasonMaxLength).IsRequired(false);
        builder.Property(x => x.ReopenReason).HasMaxLength(Incident.ReopenReasonMaxLength).IsRequired(false);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.Status);

        // Roadmap 1.1: the list's review filter and the dashboard counts read this.
        builder.Property(x => x.ReviewStatus)
               .HasMaxLength(Modules.Records.Domain.Common.ReviewStatuses.MaxLength)
               .IsRequired()
               .HasDefaultValue(Modules.Records.Domain.Common.ReviewStatuses.NotRequired);
        builder.HasIndex(x => x.UpdatedAtUtc);

        builder.Property(x => x.OccurredOn)
               .HasColumnType("datetime2")
               .IsRequired(false);

        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);
    }
}
