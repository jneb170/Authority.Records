using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The court order register (roadmap 1.20 and 3.3): one row per order the agency received, numbered per agency and
/// year, with the matters the order lists and the records in its scope.
/// </summary>
public sealed class CourtOrderConfiguration : IEntityTypeConfiguration<CourtOrder>
{
    public void Configure(EntityTypeBuilder<CourtOrder> builder)
    {
        builder.ToTable("CourtOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.KindCode).HasMaxLength(CourtOrders.KindCodeMaxLength).IsRequired();
        builder.Property(x => x.Effect).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Authority).HasMaxLength(CourtOrders.AuthorityMaxLength);
        builder.Property(x => x.Court).HasMaxLength(CourtOrders.CourtMaxLength);
        builder.Property(x => x.CauseNumber).HasMaxLength(CourtOrders.CauseNumberMaxLength);
        builder.Property(x => x.County).HasMaxLength(CourtOrders.CountyMaxLength);
        builder.Property(x => x.SubjectName).HasMaxLength(CourtOrders.SubjectNameMaxLength).IsRequired();
        builder.Property(x => x.ReceivedFrom).HasMaxLength(30);
        builder.Property(x => x.ReceivedBy).HasMaxLength(30);
        builder.Property(x => x.DueBasis).HasMaxLength(CourtOrders.DueBasisMaxLength);
        builder.Property(x => x.DueNote).HasMaxLength(CourtOrders.NoteMaxLength);
        builder.Property(x => x.Status).HasMaxLength(30).IsRequired();
        builder.Property(x => x.HoldReason).HasMaxLength(30);
        builder.Property(x => x.HoldNote).HasMaxLength(CourtOrders.NoteMaxLength);
        builder.Property(x => x.ClosedNote).HasMaxLength(CourtOrders.NoteMaxLength);
        builder.Property(x => x.ProposedOutcome).HasMaxLength(30);
        builder.Property(x => x.ProposedNote).HasMaxLength(CourtOrders.NoteMaxLength);
        builder.Property(x => x.InspectorKind).HasMaxLength(CourtOrders.InspectorKindMaxLength);
        builder.Property(x => x.InspectorName).HasMaxLength(CourtOrders.InspectorNameMaxLength);
        builder.Property(x => x.InspectionPurpose).HasMaxLength(CourtOrders.InspectionPurposeMaxLength);
        builder.Property(x => x.InspectionReleasedTo).HasMaxLength(CourtOrders.InspectorNameMaxLength);
        builder.Property(x => x.EvidenceAnswer).HasMaxLength(30);
        builder.Property(x => x.EvidenceLeftItemIds);
        // The line of another order, and no foreign key: a restored backup can bring this order back without that one, and then it stays a custodian's all the same.
        builder.Property(x => x.OfRetainedLineId);
        builder.Ignore(x => x.DisplayNumber);
        builder.Ignore(x => x.IsOnHold);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.IsBeforeCarryOut);
        builder.Ignore(x => x.IsFinishedBySystem);
        builder.Ignore(x => x.IsInspection);
        builder.Ignore(x => x.InspectionCopyIsPrivate);
        builder.Ignore(x => x.PersonStateToJournal);
        builder.Ignore(x => x.AsksOfEvidence);
        builder.Ignore(x => x.LacksDetails);

        builder.HasIndex(x => new { x.AgencyId, x.Year, x.Number }).IsUnique();
        // The queue: an agency's orders in the open statuses by the date each is worked to.
        builder.HasIndex(x => new { x.AgencyId, x.Status, x.DueOn });
        // Carried out with files still to delete: none or a few, asked for every pass of the after-commit service.
        builder.HasIndex(x => x.CarriedOutAtUtc).HasFilter("\"CarriedOutAtUtc\" IS NOT NULL AND \"Status\" = 'Confirmed'");

        builder.OwnsMany(x => x.Matters, m =>
        {
            m.ToTable("CourtOrderMatters");
            m.WithOwner().HasForeignKey(x => x.OrderId);
            m.HasKey(x => x.Id);
            m.Property(x => x.Id).ValueGeneratedNever();
            m.Property(x => x.Description).HasMaxLength(CourtOrders.MatterDescriptionMaxLength).IsRequired();
            m.Property(x => x.CaseNumber).HasMaxLength(CourtOrders.CauseNumberMaxLength);
            m.Property(x => x.ArrestingAgency).HasMaxLength(CourtOrders.ArrestingAgencyMaxLength);
            m.Property(x => x.StateTrackingNumber).HasMaxLength(CourtOrders.TrackingNumberMaxLength);
        });
        builder.Navigation(x => x.Matters).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.ScopeLines, l =>
        {
            l.ToTable("CourtOrderScopeLines");
            l.WithOwner().HasForeignKey(x => x.OrderId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
            l.Property(x => x.Disposition).HasMaxLength(20).IsRequired();
            l.Property(x => x.Note).HasMaxLength(CourtOrders.NoteMaxLength);
            l.Property(x => x.Instruction).HasMaxLength(CourtOrders.InstructionMaxLength);
            l.Property(x => x.IdentityBasis).HasMaxLength(20);
            // A record retained and closed (PR 7b-3): what lifts it, and how its line ended.
            l.Property(x => x.LiftCondition).HasMaxLength(CourtOrders.LiftConditionMaxLength);
            l.Property(x => x.EndAskedAs).HasMaxLength(20);
            l.Property(x => x.EndAuthority).HasMaxLength(CourtOrders.LiftAuthorityMaxLength);
            l.Property(x => x.EndedAs).HasMaxLength(20);
            // What a later order did to the person on a record that stays (PR 10c).
            l.Property(x => x.PersonGone).HasMaxLength(20);
            // One line per record per order; and "which orders name this record", for the slices that carry orders out.
            l.HasIndex(x => new { x.OrderId, x.RecordType, x.RecordId }).IsUnique();
            l.HasIndex(x => new { x.RecordType, x.RecordId });
            // The person's entries on a report that stays which the line takes off it (PR 5b): ids only.
            l.OwnsMany(x => x.Involvements, i =>
            {
                i.ToTable("CourtOrderLineInvolvements");
                i.WithOwner().HasForeignKey(x => x.LineId);
                i.HasKey(x => new { x.LineId, x.InvolvementId });
                i.Property(x => x.InvolvementId).ValueGeneratedNever(); // set, and so new: otherwise one that is given is taken for one that is there
            });
            l.Navigation(x => x.Involvements).UsePropertyAccessMode(PropertyAccessMode.Field);
            // What was decided of each detail learned from a record a wrongly named person is taken off (PR 8a): ids, decisions and digests only.
            l.OwnsMany(x => x.RowDecisions, d =>
            {
                d.ToTable("CourtOrderLineRowDecisions");
                d.WithOwner().HasForeignKey(x => x.LineId);
                d.HasKey(x => new { x.LineId, x.RowId });
                d.Property(x => x.RowId).ValueGeneratedNever();
                d.Property(x => x.Decision).HasMaxLength(20).IsRequired();
                d.Property(x => x.Digest).HasMaxLength(CourtOrders.DigestLength).IsRequired();
            });
            l.Navigation(x => x.RowDecisions).UsePropertyAccessMode(PropertyAccessMode.Field);
            // What a custodian decided of the own fields of the names on a record that is sealed, and what the cleared ones held (B7). The order is a
            // custodian's alone once it is carried out (D21), and nothing reads a value here before that: there is none.
            l.OwnsMany(x => x.NameFields, f =>
            {
                f.ToTable("CourtOrderLineNameFields");
                f.WithOwner().HasForeignKey(x => x.LineId);
                f.HasKey(x => new { x.LineId, x.NameId, x.Field });
                f.Property(x => x.NameId).ValueGeneratedNever();
                f.Property(x => x.Field).HasMaxLength(30).IsRequired();
                f.Property(x => x.Digest).HasMaxLength(CourtOrders.DigestLength).IsRequired();
                f.Property(x => x.Kept).HasMaxLength(Name.ModusOperandiMaxLength);
                // "Which lines kept something of this name", for the order that removes the name.
                f.HasIndex(x => x.NameId);
            });
            l.Navigation(x => x.NameFields).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        builder.Navigation(x => x.ScopeLines).UsePropertyAccessMode(PropertyAccessMode.Field);

        // What was printed under an inspection order, and for whom (D19): a custodian of records alone finds the order.
        builder.OwnsMany(x => x.InspectionPrints, p =>
        {
            p.ToTable("CourtOrderInspectionPrints");
            p.WithOwner().HasForeignKey(x => x.OrderId);
            p.HasKey(x => x.Id);
            p.Property(x => x.Id).ValueGeneratedNever();
            p.Property(x => x.InspectorKind).HasMaxLength(CourtOrders.InspectorKindMaxLength).IsRequired();
            p.Property(x => x.InspectorName).HasMaxLength(CourtOrders.InspectorNameMaxLength).IsRequired();
            p.Property(x => x.Purpose).HasMaxLength(CourtOrders.InspectionPurposeMaxLength).IsRequired();
            p.Property(x => x.ReleasedTo).HasMaxLength(CourtOrders.InspectorNameMaxLength);
        });
        builder.Navigation(x => x.InspectionPrints).UsePropertyAccessMode(PropertyAccessMode.Field);

        // The candidates a person decided the order does not cover (D8): one row per record per order.
        builder.OwnsMany(x => x.SetAsides, a =>
        {
            a.ToTable("CourtOrderSetAsides");
            a.WithOwner().HasForeignKey(x => x.OrderId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
            a.Property(x => x.Reason).HasMaxLength(30).IsRequired();
            a.Property(x => x.Note).HasMaxLength(CourtOrders.NoteMaxLength);
            a.HasIndex(x => new { x.OrderId, x.RecordType, x.RecordId }).IsUnique();
        });
        builder.Navigation(x => x.SetAsides).UsePropertyAccessMode(PropertyAccessMode.Field);

        // The letters that were recorded as sent (D10): one row per kind per order.
        builder.Ignore(x => x.PossibleLetters);
        builder.Ignore(x => x.LettersOwed);
        builder.Ignore(x => x.EndWaitsForCandidates);
        builder.OwnsMany(x => x.Letters, l =>
        {
            l.ToTable("CourtOrderLetters");
            l.WithOwner().HasForeignKey(x => x.OrderId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.Property(x => x.Kind).HasMaxLength(30).IsRequired();
            l.Property(x => x.Method).HasMaxLength(30).IsRequired();
            l.HasIndex(x => new { x.OrderId, x.Kind }).IsUnique();
        });
        builder.Navigation(x => x.Letters).UsePropertyAccessMode(PropertyAccessMode.Field);

        // The later order that lifts a carried-out one that only marks its records (D20): at most one, in a table of its own, so an order without one says so.
        builder.Ignore(x => x.IsLifted);
        builder.OwnsOne(x => x.Lift, l =>
        {
            l.ToTable("CourtOrderLifts");
            l.WithOwner().HasForeignKey(x => x.OrderId);
            l.HasKey(x => x.OrderId);
            l.Property(x => x.Authority).HasMaxLength(CourtOrders.LiftAuthorityMaxLength);
        });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}
