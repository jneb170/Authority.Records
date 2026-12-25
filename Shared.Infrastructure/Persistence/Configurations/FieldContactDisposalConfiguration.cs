using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The disposals of expired field contacts (roadmap 1.17, D20), each with the contacts it names in a table of their own.</summary>
public sealed class FieldContactDisposalConfiguration : IEntityTypeConfiguration<FieldContactDisposal>
{
    public void Configure(EntityTypeBuilder<FieldContactDisposal> builder)
    {
        builder.ToTable("FieldContactDisposals");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ScheduleItem).HasMaxLength(FieldContactDisposal.ScheduleItemMaxLength).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(FieldContactDisposal.ReasonMaxLength);

        // Two people deciding one proposal at once: the second is told that it changed.
        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        // The open proposals of the agency, and its history by the day each was carried out.
        builder.HasIndex(x => new { x.AgencyId, x.Status, x.DecidedAtUtc });

        builder.OwnsMany(x => x.Lines, l =>
        {
            l.ToTable("FieldContactDisposalLines");
            l.WithOwner().HasForeignKey(x => x.DisposalId);
            l.HasKey(x => x.Id);
            l.Property(x => x.Id).ValueGeneratedNever();
            l.HasOne<FieldContact>().WithMany().HasForeignKey(x => x.FieldContactId).OnDelete(DeleteBehavior.Restrict);
            l.HasIndex(x => x.FieldContactId);
        });
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
