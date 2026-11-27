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
