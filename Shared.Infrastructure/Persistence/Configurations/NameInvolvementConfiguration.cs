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
        builder.Ignore(x => x.AgeAtTime);

        // The report's copy of the person, in the involvement's own row (Snapshot_* columns).
        // Rows linked before copies existed have none.
        builder.OwnsOne(x => x.Snapshot, s =>
        {
            s.Property(p => p.NameType).HasMaxLength(20);
            s.Property(p => p.LastOrBusinessName).HasMaxLength(250);
            s.Property(p => p.FirstName).HasMaxLength(100);
            s.Property(p => p.MiddleName).HasMaxLength(100);
            s.Property(p => p.Address).HasMaxLength(500);
            s.Property(p => p.Phone).HasMaxLength(25);
            s.Property(p => p.PhoneExtension).HasMaxLength(10);
            s.Ignore(p => p.IsBusiness);
        });
        builder.Navigation(x => x.Snapshot).IsRequired(false);
    }
}
