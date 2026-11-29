using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// What the state program holds of each report (roadmap 1.2, specification section 5): one row per agency, source
/// record and report type. The accepted projection is kept as JSON text.
/// </summary>
public sealed class NibrsReportStateConfiguration : IEntityTypeConfiguration<NibrsReportState>
{
    public void Configure(EntityTypeBuilder<NibrsReportState> builder)
    {
        builder.ToTable("NibrsReportStates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.SourceKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ReportType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();

        builder.Property(x => x.AcceptedProjection).IsRequired();
        builder.Property(x => x.AcceptedFingerprint).HasMaxLength(NibrsReportFingerprint.MaxLength).IsRequired();
        builder.Property(x => x.CurrentFingerprint).HasMaxLength(NibrsReportFingerprint.MaxLength);
        builder.Property(x => x.AcceptedReference).HasMaxLength(NibrsReportState.ReferenceMaxLength);
        builder.Property(x => x.AcceptedOri).HasMaxLength(9);
        builder.Property(x => x.AcceptedNumber).HasMaxLength(NibrsReportState.NumberMaxLength).IsRequired();
        builder.Property(x => x.ChangeSummary).HasMaxLength(NibrsReportState.ChangeSummaryMaxLength);
        builder.Ignore(x => x.Keys);

        // One row per reported unit (specification section 5).
        builder.HasIndex(x => new { x.AgencyId, x.SourceKind, x.SourceId, x.ReportType }).IsUnique();
        // The work queue: an agency's reports by status, newest change first.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Status, x.ChangedAtUtc });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}
