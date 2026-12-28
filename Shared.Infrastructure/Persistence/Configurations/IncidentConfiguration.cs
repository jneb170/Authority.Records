using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class IncidentConfiguration : IEntityTypeConfiguration<Incident>
{
    public void Configure(EntityTypeBuilder<Incident> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 10000);

        builder.HasIndex(x => x.RecordNumber)
               .IsUnique();

        builder.Property(x => x.CFSNum)
               .HasMaxLength(30)
               .IsRequired()
               .HasDefaultValue(string.Empty);

        builder.Property(x => x.LocalNum)
               .HasMaxLength(30)
               .HasDefaultValue(string.Empty);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        // Enforce uniqueness of IncidentNum per agency (blank values are excluded — they have no number yet)
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.IncidentNum })
               .IsUnique()
               .HasFilter("\"IncidentNum\" <> ''");

        // Details is a computed [NotMapped] property — EF must not try to map it
        builder.Ignore(x => x.Details);

        builder.Property(x => x.LocationId).IsRequired(false);

        builder.Property(x => x.VoidReason)
               .HasMaxLength(Incident.VoidReasonMaxLength)
               .IsRequired(false);

        builder.Property(x => x.ReopenReason)
               .HasMaxLength(Incident.ReopenReasonMaxLength)
               .IsRequired(false);

        // The latest correction of the incident number (the owner's ruling of 14 December 2026). The number it replaced is
        // kept at any length, as the number itself is.
        builder.Property(x => x.PreviousIncidentNum).IsRequired(false);
        builder.Property(x => x.NumberCorrectionReason)
               .HasMaxLength(IncidentNumberCorrectionRules.ReasonMaxLength)
               .IsRequired(false);

        builder.Property(x => x.OccurredOn)
               .IsRequired(false);

        // #134 step 2: the offset and zone of OccurredOn, dual-written beside it.
        builder.Property(x => x.TimeZoneId).HasMaxLength(RecordTimeZone.MaxIdLength).IsRequired(false);

        // NIBRS Administrative Segment fields (roadmap 1.2): DE 2A and DE 4, DE 5.
        builder.Property(x => x.ExceptionalClearance).HasMaxLength(1).IsRequired(false);
        builder.Property(x => x.ExceptionalClearanceDate).IsRequired(false);
        builder.Ignore(x => x.IsClearedExceptionally);

        ConfigureNibrsSegments(builder);
        ConfigureEntryType(builder);
        ConfigureReview(builder);
    }

    /// <summary>
    /// Supervisor review (roadmap 1.1): the review state beside the status, the last approval, and the history of
    /// submissions, owned by the incident and loaded with it.
    /// </summary>
    private static void ConfigureReview(EntityTypeBuilder<Incident> builder)
    {
        builder.Property(x => x.ReviewStatus)
               .HasMaxLength(ReviewStatuses.MaxLength)
               .IsRequired()
               .HasDefaultValue(ReviewStatuses.NotRequired);
        builder.HasIndex(x => new { x.AgencyId, x.ReviewStatus });

        builder.Ignore(x => x.PendingReview);
        builder.Ignore(x => x.LatestReview);
        builder.Ignore(x => x.IsAwaitingReview);

        builder.OwnsMany(x => x.Reviews, r =>
        {
            r.ToTable("IncidentReviews");
            r.WithOwner().HasForeignKey(x => x.IncidentId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.HasIndex(x => new { x.IncidentId, x.SubmittedAtUtc });
            r.HasIndex(x => new { x.Outcome, x.SubmittedAtUtc });
            r.Property(x => x.Outcome).HasMaxLength(ReviewOutcomes.MaxLength).IsRequired();
            r.Property(x => x.Comments).HasMaxLength(ReportReviewRules.MaxCommentsLength);
            r.Ignore(x => x.IsPending);
        });
        builder.Navigation(x => x.Reviews).HasField("_reviews").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Amendments after approval (1.1 PR 3): who took the approved report for editing, when and why.
        builder.Ignore(x => x.EditingNeedsAmendment);
        builder.Ignore(x => x.ChangedAfterApproval);
        builder.OwnsMany(x => x.Amendments, a =>
        {
            a.ToTable("IncidentAmendments");
            a.WithOwner().HasForeignKey(x => x.IncidentId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.HasIndex(x => new { x.IncidentId, x.StartedAtUtc });
            a.Property(x => x.Reason).HasMaxLength(ReportReviewRules.MaxAmendmentReasonLength).IsRequired();
            a.Ignore(x => x.IsEnded);
            a.Ignore(x => x.LatestChangeUtc);
        });
        builder.Navigation(x => x.Amendments).HasField("_amendments").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Reopen on request (1.1 PR 8): an author asks for the closed report to be reopened; someone who may reopen
        // reports decides. At most one request waits per report, which the filtered unique index holds when two authors
        // ask at the same moment.
        builder.Ignore(x => x.PendingReopenRequest);
        builder.OwnsMany(x => x.ReopenRequests, r =>
        {
            r.ToTable("IncidentReopenRequests");
            r.WithOwner().HasForeignKey(x => x.IncidentId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.HasIndex(x => new { x.IncidentId, x.RequestedAtUtc });
            r.HasIndex(x => x.IncidentId)
             .IsUnique()
             .HasFilter($"\"Outcome\" = '{ReopenRequestOutcomes.Pending}'")
             .HasDatabaseName("IX_IncidentReopenRequests_IncidentId_Pending");
            r.HasIndex(x => new { x.Outcome, x.RequestedAtUtc });
            r.Property(x => x.Outcome).HasMaxLength(ReopenRequestOutcomes.MaxLength).IsRequired();
            r.Property(x => x.Reason).HasMaxLength(ReopenRequestOutcomes.MaxReasonLength).IsRequired();
            r.Property(x => x.DeclineReason).HasMaxLength(ReopenRequestOutcomes.MaxReasonLength);
            r.Ignore(x => x.IsPending);
        });
        builder.Navigation(x => x.ReopenRequests).HasField("_reopenRequests").UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    /// <summary>
    /// The type a report began from and the answers the entry page filled in (roadmap 4.13, entry by type): six nullable
    /// columns, and the list as a table of the report's own, loaded with it. The list holds codes and ids only.
    /// </summary>
    private static void ConfigureEntryType(EntityTypeBuilder<Incident> builder)
    {
        builder.Property(x => x.EntryPattern).HasMaxLength(EntryPatterns.NameMaxLength);
        builder.Property(x => x.StartDigest).HasMaxLength(64);
        // E22: a key belongs to one report of the agency, so two sends that race are settled here.
        builder.HasIndex(x => new { x.AgencyId, x.StartKey })
               .IsUnique()
               .HasFilter("\"StartKey\" IS NOT NULL");

        builder.OwnsMany(x => x.FilledAnswers, a =>
        {
            a.ToTable("IncidentFilledAnswers");
            a.WithOwner().HasForeignKey(x => x.IncidentId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.HasIndex(x => new { x.IncidentId, x.Answer, x.EntryId }).IsUnique();

            a.Property(x => x.Answer).HasMaxLength(IncidentFilledAnswer.AnswerMaxLength).IsRequired();
            a.Property(x => x.Value).HasMaxLength(IncidentFilledAnswer.ValueMaxLength).IsRequired();
            a.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        });
        builder.Navigation(x => x.FilledAnswers).HasField("_filledAnswers").UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    /// <summary>
    /// The NIBRS offense, victim and offender segments: owned by the incident, one table each,
    /// loaded with it. Multi-valued codes are stored as comma-separated codes ("12A,40"), in the
    /// order entered; each list is at most ten short codes.
    /// </summary>
    private static void ConfigureNibrsSegments(EntityTypeBuilder<Incident> builder)
    {
        builder.OwnsMany(x => x.Offenses, o =>
        {
            o.ToTable("IncidentOffenses");
            o.WithOwner().HasForeignKey(x => x.IncidentId);
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.HasIndex(x => new { x.IncidentId, x.OffenseCode }).IsUnique();
            o.HasIndex(x => x.OffenseCode);

            o.Property(x => x.OffenseCode).HasMaxLength(3).IsRequired();
            o.Property(x => x.AttemptedCompleted).HasMaxLength(1);
            o.Property(x => x.OffenderSuspectedOfUsing).HasMaxLength(10).IsRequired();
            o.Property(x => x.BiasMotivations).HasMaxLength(20).IsRequired();
            o.Property(x => x.LocationType).HasMaxLength(2);
            o.Property(x => x.MethodOfEntry).HasMaxLength(1);
            o.Property(x => x.CriminalActivities).HasMaxLength(10).IsRequired();
            o.Property(x => x.Weapons).HasMaxLength(20).IsRequired();
            // DE 14 1 = None or 8 = Unknown, the offense's property answer (roadmap 1.10N, D8); null when not answered.
            o.Property(x => x.PropertyLoss).HasMaxLength(1);
            // DE 20 of a 35A answered None: up to three codes joined with commas (roadmap 1.10N, D10); null when none.
            o.Property(x => x.DrugTypesNotSeized).HasMaxLength(5);
        });
        builder.Navigation(x => x.Offenses).HasField("_offenses").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Victims, v =>
        {
            v.ToTable("IncidentVictims");
            v.WithOwner().HasForeignKey(x => x.IncidentId);
            v.HasKey(x => x.Id);
            v.Property(x => x.Id).ValueGeneratedNever();
            v.HasIndex(x => new { x.IncidentId, x.SequenceNumber }).IsUnique();
            v.HasIndex(x => x.NameId);

            v.Property(x => x.VictimType).HasMaxLength(1).IsRequired();
            v.Property(x => x.OffenseCodes).HasMaxLength(50).IsRequired();
            v.Property(x => x.Age).HasMaxLength(4);
            v.Property(x => x.Sex).HasMaxLength(1);
            v.Property(x => x.Race).HasMaxLength(1);
            v.Property(x => x.Ethnicity).HasMaxLength(1);
            v.Property(x => x.ResidentStatus).HasMaxLength(1);
            v.Property(x => x.OfficerActivity).HasMaxLength(2);
            v.Property(x => x.OfficerAssignment).HasMaxLength(1);
            v.Property(x => x.OfficerOtherOri).HasMaxLength(9);
            v.Property(x => x.Circumstances).HasMaxLength(10).IsRequired();
            v.Property(x => x.JustifiableHomicideCircumstance).HasMaxLength(1);
            v.Property(x => x.Injuries).HasMaxLength(10).IsRequired();
            v.Property(x => x.Relationships).HasMaxLength(60).IsRequired();
        });
        builder.Navigation(x => x.Victims).HasField("_victims").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Offenders, o =>
        {
            o.ToTable("IncidentOffenders");
            o.WithOwner().HasForeignKey(x => x.IncidentId);
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.HasIndex(x => new { x.IncidentId, x.SequenceNumber }).IsUnique();
            o.HasIndex(x => x.NameId);

            o.Property(x => x.Age).HasMaxLength(4);
            o.Property(x => x.Sex).HasMaxLength(1);
            o.Property(x => x.Race).HasMaxLength(1);
            o.Property(x => x.Ethnicity).HasMaxLength(1);
        });
        builder.Navigation(x => x.Offenders).HasField("_offenders").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Texas DPS NIBRS addendum (roadmap 1.2): the family violence override and Segment 9 lines.
        builder.Property(x => x.TexasFamilyViolenceOverride);
        // The answer of the family violence section (post-MVP item 7); the rest of it is a table of its own.
        builder.Property(x => x.FamilyViolenceAnswer).HasMaxLength(FamilyViolenceAnswers.MaxLength);
        // The drug types reported first past three drug entries: up to two DE 20 codes joined with a comma (roadmap 1.10N, D7).
        builder.Property(x => x.NibrsDrugPriority).HasMaxLength(3);
        builder.OwnsMany(x => x.TexasSexOffenses, t =>
        {
            t.ToTable("IncidentTexasSexOffenses");
            t.WithOwner().HasForeignKey(x => x.IncidentId);
            t.HasKey(x => x.Id);
            t.Property(x => x.Id).ValueGeneratedNever();
            t.HasIndex(x => new { x.IncidentId, x.VictimSequenceNumber, x.OffenderSequenceNumber }).IsUnique();

            t.Property(x => x.Codes).HasMaxLength(30).IsRequired();
            t.Property(x => x.VictimAge).HasMaxLength(4);
            t.Property(x => x.VictimSex).HasMaxLength(1);
            t.Property(x => x.VictimRace).HasMaxLength(1);
            t.Property(x => x.VictimEthnicity).HasMaxLength(1);
            t.Property(x => x.OffenderAge).HasMaxLength(4);
            t.Property(x => x.OffenderSex).HasMaxLength(1);
            t.Property(x => x.OffenderRace).HasMaxLength(1);
            t.Property(x => x.OffenderEthnicity).HasMaxLength(1);
            t.Property(x => x.Relationship).HasMaxLength(2);
            t.Property(x => x.Weapons).HasMaxLength(12).IsRequired();
            t.Property(x => x.Injuries).HasMaxLength(10).IsRequired();
            t.Property(x => x.LocationType).HasMaxLength(2);
            t.Property(x => x.OffenderSuspectedOfUsing).HasMaxLength(6).IsRequired();
            t.Property(x => x.BiasMotivations).HasMaxLength(15).IsRequired();
            t.Ignore(x => x.CodeList);
            t.Ignore(x => x.Extended);
            t.Ignore(x => x.Line);
            t.Ignore(x => x.Label);
        });
        builder.Navigation(x => x.TexasSexOffenses).HasField("_texasSexOffenses").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Texas Segment 8's drug seizure data (roadmap 1.10N, D17): fields and gardens (T4, T5), the labs per drug type (T6
        // for spaces 259 to 264) and the precursor chemicals (T8, T9), one row per measurement (T-883).
        builder.Property(x => x.TexasMarijuanaFieldType);
        builder.Property(x => x.TexasMarijuanaFieldCount);
        builder.Property(x => x.TexasMethamphetamineLabs);
        builder.Property(x => x.TexasAmphetamineLabs);
        builder.Property(x => x.TexasP2pLabs);
        builder.Property(x => x.TexasPcpLabs);
        builder.Property(x => x.TexasCrackCocaineLabs);
        builder.Property(x => x.TexasOtherLabs);
        builder.Ignore(x => x.TexasDrugSeizure);
        builder.OwnsMany(x => x.TexasPrecursors, t =>
        {
            t.ToTable("IncidentTexasPrecursors");
            t.WithOwner().HasForeignKey(x => x.IncidentId);
            t.HasKey(x => x.Id);
            t.Property(x => x.Id).ValueGeneratedNever();
            t.HasIndex(x => new { x.IncidentId, x.Measurement }).IsUnique();
            t.Property(x => x.Measurement).HasMaxLength(2).IsRequired();
            t.Ignore(x => x.Chemical);
        });
        builder.Navigation(x => x.TexasPrecursors).HasField("_texasPrecursors").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
