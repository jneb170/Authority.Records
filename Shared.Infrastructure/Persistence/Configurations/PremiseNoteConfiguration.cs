using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The agencies' hazard notes on places (roadmap 1.12, D17). An agency-owned aggregate: the jurisdiction, agency and soft-delete filters apply
/// to it as to every such aggregate. Indexed for a place's notes, and for an agency's notes that are due (the review queue).
/// </summary>
internal sealed class PremiseNoteConfiguration : IEntityTypeConfiguration<PremiseNote>
{
    public void Configure(EntityTypeBuilder<PremiseNote> builder)
    {
        builder.ToTable("PremiseNotes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.CategoryCode).HasMaxLength(PremiseNote.CategoryCodeMaxLength).IsRequired();
        builder.Property(x => x.Remarks).HasMaxLength(PremiseNote.RemarksMaxLength);
        builder.Property(x => x.SourceType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.SourceOwnerType).HasMaxLength(20);
        builder.Property(x => x.RemovedReason).HasMaxLength(PremiseNote.RemovedReasonMaxLength);

        builder.HasIndex(x => new { x.LocationId, x.AgencyId });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.ReviewOn });

        // The location is soft deleted, never removed, while it has any.
        builder.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
    }
}
