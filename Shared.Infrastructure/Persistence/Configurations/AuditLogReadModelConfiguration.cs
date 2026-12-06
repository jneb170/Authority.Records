using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class AuditLogReadModelConfiguration : IEntityTypeConfiguration<AuditLogReadModel>
{
    public void Configure(EntityTypeBuilder<AuditLogReadModel> builder)
    {
        builder.ToTable("AuditTrailEntries");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.EventType).IsRequired();
        builder.Property(x => x.Severity).IsRequired().HasMaxLength(32);
        builder.Property(x => x.RecordType).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ActionType).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Message).IsRequired().HasMaxLength(512);
        builder.Property(x => x.Payload).IsRequired();
        builder.Property(x => x.UserDisplayName).HasMaxLength(256);

        builder.HasIndex(x => x.JurisdictionId);
        builder.HasIndex(x => x.OccurredOnUtc);
        builder.HasIndex(x => x.EventType);
        builder.HasIndex(x => x.Severity);
        builder.HasIndex(x => x.RecordType);
        builder.HasIndex(x => x.ActionType);
        builder.HasIndex(x => x.UserId);
        builder.HasIndex(x => new { x.JurisdictionId, x.OccurredOnUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.OccurredOnUtc });

        // Roadmap 1.4: access rows. The defaults are what every row written before 1.4 is: a change, from the system.
        builder.Property(x => x.Category).IsRequired().HasMaxLength(32).HasDefaultValue(AuditCategories.Change);
        builder.Property(x => x.Outcome).IsRequired().HasMaxLength(16).HasDefaultValue(AuditOutcomes.Succeeded);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(16).HasDefaultValue(AuditSources.System);
        builder.Property(x => x.ClientAddress).HasMaxLength(64);
        builder.Property(x => x.SessionId).HasMaxLength(64);
        builder.Property(x => x.RequestName).HasMaxLength(128);

        // "Rows about record X" (2.3): the row's own subject by id or by number, or one of its listed subjects.
        builder.HasIndex(x => x.AggregateId);
        builder.HasIndex(x => new { x.RecordType, x.RecordNumber });
        // Everything one session did, and everything one request wrote (its change rows with its access row).
        builder.HasIndex(x => x.SessionId);
        builder.HasIndex(x => x.CorrelationId);
        // The restrictable record the row is about (roadmap 1.3, PR 4c), read with the row and never searched by yet: no
        // index, so adding the column to a large trail is instant; "rows about record X" (2.3) adds one when it needs it.
        builder.Property(x => x.RestrictedRecordId);

        // Roadmap 1.4 PR 5: tamper evidence. Every column is nullable, so a row written before it (or by an image from
        // before it) still saves, and adding them to a large trail is instant on PostgreSQL.
        builder.Property(x => x.ContentDigest).HasMaxLength(64);
        builder.Property(x => x.RowMac).HasMaxLength(64);
        builder.Property(x => x.ChainId).HasMaxLength(96);
        builder.Property(x => x.PreviousHash).HasMaxLength(64);
        builder.Property(x => x.Hash).HasMaxLength(64);
        builder.Property(x => x.SealFlag).HasMaxLength(16);
        builder.Ignore(x => x.ListedSubjects);
        // A sequence number is used once per chain; two sealers that raced cannot both write one.
        builder.HasIndex(x => new { x.ChainId, x.ChainSequence })
            .IsUnique()
            .HasFilter("\"ChainSequence\" IS NOT NULL");
        // What the sealer has still to reach, oldest first.
        builder.HasIndex(x => x.OccurredOnUtc, "IX_AuditTrailEntries_Unsealed")
            .HasFilter("\"ChainSequence\" IS NULL");

        builder.HasMany(x => x.Subjects)
            .WithOne()
            .HasForeignKey(x => x.AuditEntryId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Subjects).HasField("_subjects").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class AuditEntrySubjectReadModelConfiguration : IEntityTypeConfiguration<AuditEntrySubjectReadModel>
{
    public void Configure(EntityTypeBuilder<AuditEntrySubjectReadModel> builder)
    {
        builder.ToTable("AuditEntrySubjects");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.Property(x => x.RecordType).IsRequired().HasMaxLength(64);

        builder.HasIndex(x => x.AuditEntryId);
        builder.HasIndex(x => x.RecordId);
        builder.HasIndex(x => new { x.RecordType, x.RecordNumber });
    }
}
