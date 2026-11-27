using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The public information request log (roadmap 1.19): one row per request, numbered per agency and year.</summary>
public sealed class ReleaseRequestConfiguration : IEntityTypeConfiguration<ReleaseRequest>
{
    public void Configure(EntityTypeBuilder<ReleaseRequest> builder)
    {
        builder.ToTable("ReleaseRequests");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.RequesterName).HasMaxLength(ReleaseRequests.RequesterNameMaxLength).IsRequired();
        builder.Property(x => x.RequesterOrganization).HasMaxLength(ReleaseRequests.RequesterOrganizationMaxLength);
        builder.Property(x => x.RequesterContact).HasMaxLength(ReleaseRequests.RequesterContactMaxLength);
        builder.Property(x => x.RequesterKind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ReceivedVia).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(ReleaseRequests.DescriptionMaxLength).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Disposition).HasMaxLength(30);
        builder.Property(x => x.ClarificationMethod).HasMaxLength(20);
        builder.Property(x => x.ClosingSummary).HasMaxLength(ReleaseRequests.SummaryMaxLength);
        builder.Ignore(x => x.DisplayNumber);
        builder.Ignore(x => x.IsClosed);
        builder.Ignore(x => x.EarliestReceipt);
        builder.Ignore(x => x.RulingWasRequested);
        builder.Ignore(x => x.ClarificationIsUnanswered);

        builder.HasIndex(x => new { x.AgencyId, x.Year, x.Number }).IsUnique();
        // The deadline queue: open requests of an agency by their due date.
        builder.HasIndex(x => new { x.AgencyId, x.Status, x.DueOn });

        builder.OwnsMany(x => x.Entries, e =>
        {
            e.ToTable("ReleaseRequestEntries");
            e.WithOwner().HasForeignKey(x => x.RequestId);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasMaxLength(40).IsRequired();
            e.Property(x => x.Note).HasMaxLength(ReleaseRequests.EntryNoteMaxLength);
        });
        builder.Navigation(x => x.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.RecordLinks, l =>
        {
            l.ToTable("ReleaseRequestRecordLinks");
            l.WithOwner().HasForeignKey(x => x.RequestId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
            l.HasIndex(x => new { x.RecordType, x.RecordId });
        });
        builder.Navigation(x => x.RecordLinks).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>Victim pseudonyms (roadmap 1.19, CCP ch. 58): one row per pseudonym recorded, at most one in force per involvement.</summary>
public sealed class VictimPseudonymConfiguration : IEntityTypeConfiguration<VictimPseudonym>
{
    /// <summary>The filter of the one-in-force index, in SQLite and SQL Server syntax (PostgreSQL's is in <c>AppDbContext.PostgresIndexFilters</c>).</summary>
    public const string InForceFilter = "[WithdrawnAtUtc] IS NULL";

    public void Configure(EntityTypeBuilder<VictimPseudonym> builder)
    {
        builder.ToTable("VictimPseudonyms");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Pseudonym).HasMaxLength(VictimPseudonyms.PseudonymMaxLength).IsRequired();
        builder.Property(x => x.Basis).HasMaxLength(40).IsRequired();
        builder.Property(x => x.BasisCitation).HasMaxLength(VictimPseudonyms.CitationMaxLength);
        builder.Property(x => x.WithdrawalReason).HasMaxLength(VictimPseudonyms.ReasonMaxLength);
        builder.Ignore(x => x.IsInForce);

        builder.HasIndex(x => x.InvolvementId).IsUnique().HasFilter(InForceFilter);
        builder.HasIndex(x => new { x.AgencyId, x.OwnerType, x.OwnerId });
        builder.Ignore(x => x.OutstandingDuties);

        builder.OwnsMany(x => x.DutiesDone, d =>
        {
            d.ToTable("VictimPseudonymDuties");
            d.WithOwner().HasForeignKey(x => x.PseudonymId);
            d.HasKey(x => x.Id);
            d.Property(x => x.Id).ValueGeneratedNever();
            d.Property(x => x.Duty).HasMaxLength(40).IsRequired();
            d.Property(x => x.Note).HasMaxLength(VictimPseudonyms.ReasonMaxLength);
        });
        builder.Navigation(x => x.DutiesDone).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// Release copies (roadmap 1.19): one row per copy of one incident under one request, with its decisions, the clerk's
/// confirmations and the users who prepared it (D19). The issued file is stored apart (PR 3b).
/// </summary>
public sealed class ReleaseCopyConfiguration : IEntityTypeConfiguration<ReleaseCopy>
{
    public void Configure(EntityTypeBuilder<ReleaseCopy> builder)
    {
        builder.ToTable("ReleaseCopies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ContentSha256).HasMaxLength(64);
        builder.Property(x => x.DiscardReason).HasMaxLength(ReleaseCopies.NoteMaxLength);
        builder.Ignore(x => x.IsDraft);
        builder.Ignore(x => x.IsIssued);

        builder.HasIndex(x => new { x.RequestId, x.Sequence }).IsUnique();
        builder.HasIndex(x => new { x.AgencyId, x.RecordType, x.RecordId });

        builder.OwnsMany(x => x.Decisions, d =>
        {
            d.ToTable("ReleaseCopyDecisions");
            d.WithOwner().HasForeignKey(x => x.CopyId);
            d.HasKey(x => x.Id);
            d.Property(x => x.Id).ValueGeneratedNever();
            d.Property(x => x.ElementKey).HasMaxLength(ReleaseCopies.ElementKeyMaxLength).IsRequired();
            d.Property(x => x.Decision).HasMaxLength(20).IsRequired();
            d.Property(x => x.ReasonCode).HasMaxLength(40);
            d.Property(x => x.ReasonLabel).HasMaxLength(300);
            d.Property(x => x.PrintedCitation).HasMaxLength(100);
            d.Property(x => x.Note).HasMaxLength(ReleaseCopies.NoteMaxLength);
            d.Property(x => x.Fingerprint).HasMaxLength(64);
            d.Ignore(x => x.IsIncluded);
            d.HasIndex(x => new { x.CopyId, x.ElementKey }).IsUnique();
        });
        builder.Navigation(x => x.Decisions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Confirmations, c =>
        {
            c.ToTable("ReleaseCopyConfirmations");
            c.WithOwner().HasForeignKey(x => x.CopyId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            c.Property(x => x.Key).HasMaxLength(ReleaseCopies.ElementKeyMaxLength).IsRequired();
        });
        builder.Navigation(x => x.Confirmations).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Preparers, u =>
        {
            u.ToTable("ReleaseCopyPreparers");
            u.WithOwner().HasForeignKey(x => x.CopyId);
            u.HasKey(x => x.Id);
            u.Property(x => x.Id).ValueGeneratedNever();
            u.HasIndex(x => new { x.CopyId, x.UserId }).IsUnique();
        });
        builder.Navigation(x => x.Preparers).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>The issued file of a release copy (roadmap 1.19, D21): written once, never changed.</summary>
public sealed class ReleaseCopyFileConfiguration : IEntityTypeConfiguration<ReleaseCopyFile>
{
    public void Configure(EntityTypeBuilder<ReleaseCopyFile> builder)
    {
        builder.ToTable("ReleaseCopyFiles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.CopyId).IsUnique();
    }
}
