using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The records each user changed, and when they last did (roadmap 2.2): one row per user, agency and record.</summary>
public sealed class UserRecordChangeConfiguration : IEntityTypeConfiguration<UserRecordChange>
{
    public void Configure(EntityTypeBuilder<UserRecordChange> builder)
    {
        builder.ToTable("UserRecordChanges");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // The save looks a user's rows up by record; the home page reads them by type, and pruning keeps the newest.
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.RecordId }).IsUnique();
        builder.HasIndex(x => new { x.UserId, x.AgencyId, x.LastChangedAtUtc });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
