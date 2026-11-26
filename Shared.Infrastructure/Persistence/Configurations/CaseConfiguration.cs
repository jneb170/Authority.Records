using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

public sealed class CaseConfiguration : IEntityTypeConfiguration<Case>
{
    public void Configure(EntityTypeBuilder<Case> builder)
    {
        builder.ToTable("Cases");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // One case per incident.
        builder.HasIndex(x => x.IncidentId).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Status });
        builder.HasIndex(x => x.PrimaryInvestigatorUserId);

        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Disposition).HasMaxLength(50);
        builder.Property(x => x.DispositionReason).HasMaxLength(Case.MaxReasonLength);
        builder.Property(x => x.ScreeningDecision).HasMaxLength(20);
        builder.Property(x => x.ScreeningDeclineReason).HasMaxLength(50);
        builder.Ignore(x => x.AwaitingScreening);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.OwnsMany(x => x.Assignments, a =>
        {
            a.ToTable("CaseAssignments");
            a.WithOwner().HasForeignKey(x => x.CaseId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.Property(x => x.Reason).HasMaxLength(Case.MaxReasonLength);
            a.HasIndex(x => x.ToUserId);
        });
        builder.Navigation(x => x.Assignments).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.StatusChanges, s =>
        {
            s.ToTable("CaseStatusChanges");
            s.WithOwner().HasForeignKey(x => x.CaseId);
            s.HasKey(x => x.Id);
            s.Property(x => x.Id).ValueGeneratedNever();
            s.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(30);
            s.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
            s.Property(x => x.Disposition).HasMaxLength(50);
            s.Property(x => x.Reason).HasMaxLength(Case.MaxReasonLength);
        });
        builder.Navigation(x => x.StatusChanges).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.PendingClosureRequest);
        builder.Ignore(x => x.LatestClosureRequest);
        builder.Ignore(x => x.ReturnedClosureRequest);
        builder.OwnsMany(x => x.ClosureRequests, r =>
        {
            r.ToTable("CaseClosureRequests");
            r.WithOwner().HasForeignKey(x => x.CaseId);
            r.HasKey(x => x.Id);
            r.Property(x => x.Id).ValueGeneratedNever();
            r.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            r.Property(x => x.Disposition).HasMaxLength(50).IsRequired();
            r.Property(x => x.Reason).HasMaxLength(Case.MaxReasonLength).IsRequired();
            r.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
            r.Property(x => x.DecisionNote).HasMaxLength(Case.MaxReasonLength);
            r.Property(x => x.ExceptionalClearanceCode).HasMaxLength(1);
            r.Ignore(x => x.IsPending);
            r.Ignore(x => x.WasSelfDecided);
            r.Ignore(x => x.ExceptionalClearance);
        });
        builder.Navigation(x => x.ClosureRequests).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class CaseActivityConfiguration : IEntityTypeConfiguration<CaseActivity>
{
    public void Configure(EntityTypeBuilder<CaseActivity> builder)
    {
        builder.ToTable("CaseActivities");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Each entry is its own row with its own concurrency token: logging on a case never
        // conflicts with another log entry or with an assignment or status change.
        builder.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaseId, x.PerformedOnUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        builder.Property(x => x.TypeCode).HasMaxLength(CaseActivity.MaxTypeCodeLength).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(CaseActivity.MaxSummaryLength).IsRequired();
        builder.Property(x => x.StrikeReason).HasMaxLength(CaseActivity.MaxStrikeReasonLength);
        builder.Ignore(x => x.IsStruck);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

public sealed class CaseSolvabilityAssessmentConfiguration : IEntityTypeConfiguration<CaseSolvabilityAssessment>
{
    public void Configure(EntityTypeBuilder<CaseSolvabilityAssessment> builder)
    {
        builder.ToTable("CaseSolvabilityAssessments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Append-only rows beside the case, like activities: the latest per case is the current answer.
        builder.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaseId, x.AssessedOnUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        builder.Property(x => x.Factors).HasMaxLength(CaseSolvabilityAssessment.MaxFactorsLength).IsRequired();
        builder.Ignore(x => x.FactorCodes);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

public sealed class CaseTaskConfiguration : IEntityTypeConfiguration<CaseTask>
{
    public void Configure(EntityTypeBuilder<CaseTask> builder)
    {
        builder.ToTable("CaseTasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Like activity entries, each task is its own row with its own concurrency token.
        builder.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaseId, x.Status });
        builder.HasIndex(x => new { x.AssigneeUserId, x.Status, x.DueOn });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        builder.Property(x => x.TypeCode).HasMaxLength(CaseActivity.MaxTypeCodeLength).IsRequired();
        builder.Property(x => x.Instructions).HasMaxLength(CaseTask.MaxInstructionsLength).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.CancelReason).HasMaxLength(CaseTask.MaxCancelReasonLength);
        builder.Ignore(x => x.IsOpen);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

public sealed class CaseReadModelConfiguration : IEntityTypeConfiguration<CaseReadModel>
{
    public void Configure(EntityTypeBuilder<CaseReadModel> builder)
    {
        builder.ToTable("CaseReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.HasIndex(x => x.IncidentId).IsUnique();
        builder.HasIndex(x => x.IncidentRecordNumber);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Status });
        builder.HasIndex(x => x.PrimaryInvestigatorUserId);

        builder.Property(x => x.IncidentNum).IsRequired();
        builder.Property(x => x.IncidentSummary).HasMaxLength(CaseReadModel.MaxSummaryLength).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Disposition).HasMaxLength(50);
        builder.Property(x => x.ScreeningDecision).HasMaxLength(20);
        builder.Property(x => x.SolvabilityFactors).HasMaxLength(CaseSolvabilityAssessment.MaxFactorsLength);
        builder.Property(x => x.PendingRequestKind).HasMaxLength(20);
        builder.Property(x => x.PendingRequestDisposition).HasMaxLength(50);
        builder.Property(x => x.LatestFilingStatus).HasMaxLength(20);
        builder.Ignore(x => x.ToFile);
    }
}

public sealed class CaseFilingConfiguration : IEntityTypeConfiguration<CaseFiling>
{
    public void Configure(EntityTypeBuilder<CaseFiling> builder)
    {
        builder.ToTable("CaseFilings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Like tasks, each filing is its own row with its own concurrency token; the number is
        // unique within the case, so two drafts started at once can't share one.
        builder.HasOne<Case>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaseId, x.Number }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Status });
        builder.HasIndex(x => x.DefendantNameId);

        builder.Property(x => x.CustodyStatus).HasMaxLength(CaseFiling.MaxCodeLength).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.FilingMethod).HasMaxLength(CaseFiling.MaxCodeLength);
        builder.Property(x => x.ProsecutorCaseNumber).HasMaxLength(CaseFiling.MaxCaseNumberLength);
        builder.Property(x => x.DeclineReason).HasMaxLength(CaseFiling.MaxCodeLength);
        builder.Property(x => x.DecisionNote).HasMaxLength(CaseFiling.MaxNoteLength);
        builder.Ignore(x => x.IsDraft);
        builder.Ignore(x => x.IsAwaitingDecision);
        builder.Ignore(x => x.IsOpen);
        builder.Ignore(x => x.TakesDisclosures);
        builder.Ignore(x => x.FiledCharges);
        builder.Ignore(x => x.AcceptedCharges);
        builder.Ignore(x => x.UnansweredChecklistItems);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.OwnsMany(x => x.Charges, c =>
        {
            c.ToTable("CaseFilingCharges");
            c.WithOwner().HasForeignKey(x => x.FilingId);
            c.HasKey(x => x.Id);
            c.Property(x => x.Id).ValueGeneratedNever();
            c.Property(x => x.Stage).HasMaxLength(20).IsRequired();
            c.Property(x => x.OffenseName).HasMaxLength(CaseFiling.MaxChargeTextLength).IsRequired();
            c.Property(x => x.StatuteCitation).HasMaxLength(CaseFiling.MaxChargeTextLength);
            c.Property(x => x.OffenseLevel).HasMaxLength(CaseFiling.MaxChargeTextLength);
            c.Property(x => x.DpsOffenseCode).HasMaxLength(20);
            c.HasIndex(x => x.ChargeId);
        });
        builder.Navigation(x => x.Charges).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Checklist, a =>
        {
            a.ToTable("CaseFilingChecklistAnswers");
            a.WithOwner().HasForeignKey(x => x.FilingId);
            a.HasKey(x => x.Id);
            a.Property(x => x.Id).ValueGeneratedNever();
            a.Property(x => x.ItemCode).HasMaxLength(CaseFiling.MaxCodeLength).IsRequired();
            a.Property(x => x.Label).HasMaxLength(CaseFiling.MaxChargeTextLength).IsRequired();
            a.Property(x => x.Answer).HasMaxLength(20).IsRequired();
            a.Property(x => x.Note).HasMaxLength(CaseFiling.MaxChecklistNoteLength);
        });
        builder.Navigation(x => x.Checklist).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.Disclosures, d =>
        {
            d.ToTable("CaseFilingDisclosures");
            d.WithOwner().HasForeignKey(x => x.FilingId);
            d.HasKey(x => x.Id);
            d.Property(x => x.Id).ValueGeneratedNever();
            d.HasIndex(x => new { x.FilingId, x.Number }).IsUnique();
            d.Ignore(x => x.IsSupplemental);
        });
        builder.Navigation(x => x.Disclosures).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(x => x.DisclosedItems, i =>
        {
            i.ToTable("CaseFilingDisclosedItems");
            i.WithOwner().HasForeignKey(x => x.FilingId);
            i.HasKey(x => x.Id);
            i.Property(x => x.Id).ValueGeneratedNever();
            i.Property(x => x.ItemType).HasMaxLength(20).IsRequired();
            i.Property(x => x.Fingerprint).HasMaxLength(CaseFiling.MaxFingerprintLength).IsRequired();
            i.HasIndex(x => new { x.ItemType, x.ItemId });
        });
        builder.Navigation(x => x.DisclosedItems).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class CaseFilingPacketConfiguration : IEntityTypeConfiguration<CaseFilingPacket>
{
    public void Configure(EntityTypeBuilder<CaseFilingPacket> builder)
    {
        // The packet as sent, one per disclosure, kept apart from the filing so loading a filing
        // never reads the documents.
        builder.ToTable("CaseFilingPackets");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<CaseFiling>().WithMany().HasForeignKey(x => x.FilingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.FilingId, x.DisclosureNumber }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
        builder.Property(x => x.Content).IsRequired();
    }
}

public sealed class CaseFilingExportConfiguration : IEntityTypeConfiguration<CaseFilingExport>
{
    public void Configure(EntityTypeBuilder<CaseFilingExport> builder)
    {
        builder.ToTable("CaseFilingExports");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<CaseFiling>().WithMany().HasForeignKey(x => x.FilingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.FilingId, x.ExportedAtUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}
