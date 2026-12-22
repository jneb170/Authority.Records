using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>An arrest's booking and state numbers (post-MVP item 5): one row per arrest, which goes when the arrest does.</summary>
internal sealed class ArrestTrackingConfiguration : IEntityTypeConfiguration<ArrestTracking>
{
    public void Configure(EntityTypeBuilder<ArrestTracking> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.BookingNumber).HasMaxLength(ArrestTrackingRules.MaxBookingNumberLength);
        builder.Property(x => x.StateTrackingNumber).HasMaxLength(ArrestTrackingRules.MaxNumberLength);
        builder.Property(x => x.StateIdNumber).HasMaxLength(ArrestTrackingRules.MaxStateIdLength);

        builder.HasIndex(x => x.ArrestId).IsUnique();
        // The arrests with the same tracking number (D8), within the agency.
        builder.HasIndex(x => new { x.AgencyId, x.StateTrackingNumber });

        builder.HasOne<Arrest>().WithMany().HasForeignKey(x => x.ArrestId).OnDelete(DeleteBehavior.Cascade);

        // A charge's number within the arrest's (a TRS in Texas). It goes with its charge line, so a line taken off the arrest
        // leaves none.
        builder.OwnsMany(x => x.Suffixes, s =>
        {
            s.ToTable("ArrestChargeSuffixes");
            s.WithOwner().HasForeignKey(x => x.ArrestTrackingId);
            s.HasKey(x => x.Id);
            s.Property(x => x.Id).ValueGeneratedNever();
            s.Property(x => x.Suffix).HasMaxLength(ArrestTrackingRules.MaxSuffixLength).IsRequired();
            s.HasIndex(x => new { x.ArrestTrackingId, x.Suffix }).IsUnique();
            s.HasOne<ArrestChargeLink>().WithMany().HasForeignKey(x => x.ArrestChargeLinkId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Navigation(x => x.Suffixes).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
