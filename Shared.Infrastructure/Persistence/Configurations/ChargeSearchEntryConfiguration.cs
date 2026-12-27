using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// An agency's shorthand for charges and the charges it moved up (post-MVP item 11): one row per line, each the only one of
/// its kind and key in the agency.
/// </summary>
internal sealed class ChargeSearchEntryConfiguration : IEntityTypeConfiguration<ChargeSearchEntry>
{
    public void Configure(EntityTypeBuilder<ChargeSearchEntry> builder)
    {
        builder.ToTable("ChargeSearchEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Key).HasMaxLength(ChargeSearchEntry.KeyMaxLength).IsRequired();
        builder.Property(x => x.Words).HasMaxLength(ChargeShorthand.MaxWordsLength).IsRequired();
        builder.Property(x => x.Finds).HasMaxLength(ChargeSearchEntry.FindsMaxLength).IsRequired();
        builder.Property(x => x.IsEnabled).IsRequired();
        builder.Property(x => x.StateCode).HasMaxLength(Charge.DpsOffenseCodeLength);
        // As wide as the charge's own columns (ChargeConfiguration).
        builder.Property(x => x.StatuteCode).HasMaxLength(10);
        builder.Property(x => x.StatuteCitation).HasMaxLength(50);
        builder.Property(x => x.OffenseName).HasMaxLength(ChargeSearchEntry.OffenseNameMaxLength).IsRequired();
        builder.Ignore(x => x.FindList);
        // Two administrators' changes of one line at once: the later is refused, so the audit log's "it was" is what it was.
        builder.Property(x => x.UpdatedAtUtc).IsConcurrencyToken();

        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.Kind, x.Key }).IsUnique();
    }
}
