using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// A month's NIBRS submission (roadmap 1.15, D1, "Data and migrations"), with its items owned
/// (<c>NibrsSubmissionItems</c>). Its file, its responses and their result lines are apart, so reading the submission never
/// reads the bytes. Enums are stored as strings, as <c>NibrsReportStates</c> stores them.
/// </summary>
public sealed class NibrsSubmissionConfiguration : IEntityTypeConfiguration<NibrsSubmission>
{
    public void Configure(EntityTypeBuilder<NibrsSubmission> builder)
    {
        builder.ToTable("NibrsSubmissions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // The writer's format (D7, roadmap 1.15 PR 2) by name, as every enum here is stored.
        builder.Property(x => x.Format).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Ori).HasMaxLength(9).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.FailureReason).HasMaxLength(NibrsSubmission.FailureReasonMaxLength);
        builder.Property(x => x.FileSha256).HasMaxLength(NibrsSubmission.Sha256Length);
        builder.Property(x => x.StateReference).HasMaxLength(NibrsSubmission.StateReferenceMaxLength);
        builder.Ignore(x => x.ReportingMonthStart);
        builder.Ignore(x => x.ReportingMonthEnd);
        builder.Ignore(x => x.HasFile);
        builder.Ignore(x => x.IncludedReportList);
        // The clerk's additions (D3 (f)), kept with the request (owner ruling 2 on #634): at most MaxIncludedReports
        // sources of about 45 characters each, so unbounded text.
        builder.Property(x => x.IncludedReports);

        // One unsent submission per agency (D17): a second preparation while one is preparing or prepared is refused by
        // the database as well as by the handler.
        builder.HasIndex(x => x.AgencyId)
            .IsUnique()
            .HasFilter("\"Status\" IN ('Preparing', 'Prepared')")
            .HasDatabaseName("IX_NibrsSubmissions_AgencyId_Unsent");
        // The agency's submissions by month.
        builder.HasIndex(x => new { x.AgencyId, x.ReportingYear, x.ReportingMonth });
        // The agency's running number.
        builder.HasIndex(x => new { x.AgencyId, x.Sequence }).IsUnique();

        builder.OwnsMany(x => x.Items, i =>
        {
            i.ToTable("NibrsSubmissionItems");
            i.WithOwner().HasForeignKey(x => x.SubmissionId);
            i.HasKey(x => x.Id);
            i.Property(x => x.Id).ValueGeneratedNever();

            i.Property(x => x.SourceKind).HasConversion<string>().HasMaxLength(20);
            i.Property(x => x.ReportType).HasConversion<string>().HasMaxLength(30);
            i.Property(x => x.Action).HasConversion<string>().HasMaxLength(20).IsRequired();
            i.Property(x => x.HoldReasons).HasMaxLength(NibrsSubmissionItem.HoldReasonsMaxLength);
            i.Property(x => x.HeldRules).HasMaxLength(NibrsSubmissionItem.HeldRulesMaxLength);
            i.Property(x => x.Fingerprint).HasMaxLength(NibrsReportFingerprint.MaxLength);
            i.Property(x => x.ReportNumber).HasMaxLength(NibrsReportState.NumberMaxLength);
            i.Property(x => x.DeleteOri).HasMaxLength(9);
            i.Property(x => x.DeleteNumber).HasMaxLength(NibrsReportState.NumberMaxLength);
            i.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(30).IsRequired();
            i.Property(x => x.OutcomeSource).HasConversion<string>().HasMaxLength(20);
            i.Property(x => x.PriorOutcome).HasConversion<string>().HasMaxLength(30);
            i.Property(x => x.PriorOutcomeSource).HasConversion<string>().HasMaxLength(20);
            i.Ignore(x => x.HeldRuleList);
            i.Ignore(x => x.ContributingRecordList);

            // A report's items across submissions: its last submission, and whether it waits at the state or was rejected
            // unchanged (D3, D16).
            i.HasIndex(x => new { x.AgencyId, x.SourceKind, x.SourceId });
        });
        builder.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>A submission's file, stored as written (D24); one per submission.</summary>
public sealed class NibrsSubmissionFileConfiguration : IEntityTypeConfiguration<NibrsSubmissionStoredFile>
{
    public void Configure(EntityTypeBuilder<NibrsSubmissionStoredFile> builder)
    {
        builder.ToTable("NibrsSubmissionFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.FileName).HasMaxLength(NibrsSubmissionFileContent.FileNameMaxLength).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(NibrsSubmission.Sha256Length).IsRequired();
        builder.HasIndex(x => x.SubmissionId).IsUnique();
    }
}

/// <summary>A response file the state returned, stored as received (D24).</summary>
public sealed class NibrsSubmissionResponseConfiguration : IEntityTypeConfiguration<NibrsSubmissionResponse>
{
    public void Configure(EntityTypeBuilder<NibrsSubmissionResponse> builder)
    {
        builder.ToTable("NibrsSubmissionResponses");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.FileName).HasMaxLength(NibrsSubmissionFileContent.FileNameMaxLength).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(NibrsSubmission.Sha256Length).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.HasIndex(x => new { x.SubmissionId, x.LoadedAtUtc });
        // A live response's place is its own: they are removed latest first.
        builder.HasIndex(x => new { x.SubmissionId, x.Sequence })
            .IsUnique()
            .HasFilter("\"RemovedAtUtc\" IS NULL")
            .HasDatabaseName("IX_NibrsSubmissionResponses_SubmissionId_Sequence_Live");
    }
}

/// <summary>The error and warning lines a response returned, and the errors a clerk recorded by hand (D13).</summary>
public sealed class NibrsSubmissionResultConfiguration : IEntityTypeConfiguration<NibrsSubmissionResult>
{
    public void Configure(EntityTypeBuilder<NibrsSubmissionResult> builder)
    {
        builder.ToTable("NibrsSubmissionResults");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.Number).HasMaxLength(NibrsSubmissionResult.NumberMaxLength).IsRequired();
        builder.Property(x => x.SegmentLevel).HasMaxLength(NibrsSubmissionResult.SegmentLevelMaxLength);
        builder.Property(x => x.DataElement).HasMaxLength(NibrsSubmissionResult.DataElementMaxLength);
        builder.Property(x => x.ValueInError).HasMaxLength(NibrsSubmissionResult.ValueMaxLength);
        builder.Property(x => x.Message).HasMaxLength(NibrsSubmissionResult.MessageMaxLength);
        builder.Property(x => x.ReturnedNumber).HasMaxLength(NibrsSubmissionResult.ReturnedNumberMaxLength);

        builder.HasIndex(x => new { x.SubmissionId, x.ItemId });
        builder.HasIndex(x => x.ResponseId);
    }
}
