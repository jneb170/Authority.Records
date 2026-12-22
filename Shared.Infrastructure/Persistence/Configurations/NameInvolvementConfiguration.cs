using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class NameInvolvementConfiguration : IEntityTypeConfiguration<NameInvolvement>
{
    public void Configure(EntityTypeBuilder<NameInvolvement> builder)
    {
        builder.ConfigureInvolvementLink("NameInvolvements", nameof(NameInvolvement.NameId));

        builder.HasOne<Name>()
               .WithMany()
               .HasForeignKey(x => x.NameId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.DescriptionAtTime).HasMaxLength(NameInvolvement.DescriptionMaxLength).IsRequired(false);

        // The report's copy of the person, in the involvement's own row (Snapshot_* columns).
        // Rows linked before copies existed have none.
        builder.OwnsOne(x => x.Snapshot, s => s.ConfigureColumns());
        builder.Navigation(x => x.Snapshot).IsRequired(false);
    }
}
