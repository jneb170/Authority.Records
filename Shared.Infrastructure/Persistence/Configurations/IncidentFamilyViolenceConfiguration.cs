using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// An incident's family violence section (post-MVP item 7): one row per incident, which goes when the incident does, and a row per victim. A
/// victim's row names their entry on the report without a foreign key: an entry is taken off a report by marking it, so a reader joins the
/// entries that are there now.
/// </summary>
internal sealed class IncidentFamilyViolenceConfiguration : IEntityTypeConfiguration<IncidentFamilyViolence>
{
    public void Configure(EntityTypeBuilder<IncidentFamilyViolence> builder)
    {
        builder.ToTable("IncidentFamilyViolences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EarlierViolence).HasMaxLength(FamilyViolenceAnswers.MaxLength);
        builder.Property(x => x.OrderRequestedBy).HasMaxLength(FamilyViolenceAnswers.MaxLength);

        builder.HasIndex(x => x.IncidentId).IsUnique();
        builder.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);

        builder.OwnsMany(x => x.Victims, v =>
        {
            v.ToTable("IncidentFamilyViolenceVictims");
            v.WithOwner().HasForeignKey(x => x.SectionId);
            v.HasKey(x => x.Id);
            v.Property(x => x.Id).ValueGeneratedNever();
            v.HasIndex(x => new { x.SectionId, x.InvolvementId }).IsUnique();
            v.HasIndex(x => x.InvolvementId);
            v.Property(x => x.NoticeNotGiven).HasMaxLength(FamilyViolenceAnswers.MaxLength);
            v.Property(x => x.Injury).HasMaxLength(FamilyViolenceAnswers.MaxLength);
            v.Property(x => x.Lethality).HasMaxLength(FamilyViolenceAnswers.MaxLength);
        });
        builder.Navigation(x => x.Victims).HasField("_victims").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
