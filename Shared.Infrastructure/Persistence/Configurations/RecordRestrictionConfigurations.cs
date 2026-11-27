using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The restrictions each restricted record carries (roadmap 1.3): one row per restricted record.</summary>
public sealed class RestrictedRecordConfiguration : IEntityTypeConfiguration<RestrictedRecord>
{
    public void Configure(EntityTypeBuilder<RestrictedRecord> builder)
    {
        builder.ToTable("RestrictedRecords");
        builder.HasKey(x => x.RecordId);
        builder.Property(x => x.RecordId).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        builder.Ignore(x => x.Flags);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>Who qualifies to see a restricted record through their part in it (roadmap 1.3).</summary>
public sealed class RecordAccessGrantConfiguration : IEntityTypeConfiguration<RecordAccessGrant>
{
    public void Configure(EntityTypeBuilder<RecordAccessGrant> builder)
    {
        builder.ToTable("RecordAccessGrants");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Reason).HasConversion<int>();
        // The visibility rule's EXISTS looks a grant up by record and user.
        builder.HasIndex(x => new { x.RecordId, x.UserId, x.Reason }).IsUnique();
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
