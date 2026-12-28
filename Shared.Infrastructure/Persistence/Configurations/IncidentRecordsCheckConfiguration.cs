using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Records' check of approved incident reports (post-MVP item 14): rows beside the report, added and never changed.</summary>
public sealed class IncidentRecordsCheckConfiguration : IEntityTypeConfiguration<IncidentRecordsCheck>
{
    public void Configure(EntityTypeBuilder<IncidentRecordsCheck> builder)
    {
        builder.ToTable("IncidentRecordsChecks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Outcome).HasMaxLength(RecordsCheckOutcomes.MaxLength).IsRequired();
        builder.Property(x => x.Answer).HasMaxLength(RecordsCheckAnswers.MaxLength);
        builder.Property(x => x.Note).HasMaxLength(RecordsCheckOutcomes.MaxNoteLength);
        // The list: a report's rows with how far each looked, and its latest row. The number is unique on a report, so of two
        // steps taken at the same moment the second is refused (RecordsCheckSteps.SaveAsync).
        builder.HasIndex(x => new { x.IncidentId, x.BasisUtc });
        builder.HasIndex(x => new { x.IncidentId, x.StepNumber }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
