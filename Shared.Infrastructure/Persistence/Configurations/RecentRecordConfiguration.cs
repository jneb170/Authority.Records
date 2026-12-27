using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The records each user opened or used lately (roadmap 5.1): one row per user, agency and record.</summary>
public sealed class RecentRecordConfiguration : IEntityTypeConfiguration<RecentRecord>
{
    public void Configure(EntityTypeBuilder<RecentRecord> builder)
    {
        builder.ToTable("RecentRecords");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // A record is on a user's list once; the list reads a user's rows in an agency, newest first.
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.RecordType, x.RecordId }).IsUnique();
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.LastAtUtc });
        // The daily pass deletes an agency's old rows.
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId, x.LastAtUtc });
    }
}
