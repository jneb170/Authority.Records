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
            r.Ignore(x => x.IsPending);
            r.Ignore(x => x.WasSelfDecided);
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
    }
}
