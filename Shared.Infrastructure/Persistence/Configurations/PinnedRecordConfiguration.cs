using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The records each user pinned (roadmap 5.5): one row per user, agency and record.</summary>
public sealed class PinnedRecordConfiguration : IEntityTypeConfiguration<PinnedRecord>
{
    public void Configure(EntityTypeBuilder<PinnedRecord> builder)
    {
        builder.ToTable("PinnedRecords");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // A record is pinned once; the list reads a user's pins in an agency, newest first.
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.RecordId }).IsUnique();
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.PinnedAtUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
