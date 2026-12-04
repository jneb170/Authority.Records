using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common.Implementations;

namespace Shared.Infrastructure.Persistence.Configurations;

internal sealed class AgencySequenceCounterEntityConfiguration : IEntityTypeConfiguration<AgencySequenceCounter>
{
    public void Configure(EntityTypeBuilder<AgencySequenceCounter> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.CounterKey)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.NextValue)
            .IsRequired();

        // Optimistic concurrency: AppDbContext renews the token on every write (UpdateRowVersions).
        builder.Property(x => x.RowVersion)
            .IsConcurrencyToken();

        // One counter per key per agency per year
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.CounterKey, x.Year })
            .IsUnique();
    }
}
