using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The officers named on an incident (post-MVP item 1: its reporting officer and assisting officers) or an arrest (PR 2: its arresting, transporting and assisting officers).</summary>
public sealed class OfficerOfRecordConfiguration : IEntityTypeConfiguration<OfficerOfRecord>
{
    public void Configure(EntityTypeBuilder<OfficerOfRecord> builder)
    {
        builder.ToTable("OfficersOfRecord");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Role).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(OfficerOfRecord.NameMaxLength).IsRequired();
        builder.Property(x => x.BadgeNumber).HasMaxLength(Personnel.BadgeNumberMaxLength);
        builder.Property(x => x.OtherAgency).HasMaxLength(OfficerOfRecord.AgencyMaxLength);
        builder.HasIndex(x => new { x.OwnerId, x.Role, x.Position });
        // One reporting officer per record, whatever two saves at once would write (the lock and version keep them apart too).
        builder.HasIndex(x => x.OwnerId).IsUnique().HasFilter("\"Role\" = 'Reporting'").HasDatabaseName("IX_OfficersOfRecord_OneReporting");
        // One arresting officer and one transporting officer per arrest (PR 2), likewise.
        builder.HasIndex(x => new { x.OwnerId, x.Role }).IsUnique().HasFilter("\"Role\" IN ('Arresting', 'Transporting')")
            .HasDatabaseName("IX_OfficersOfRecord_OneArrestingOneTransporting");
        // The records an agency user is named on, for their grants and, later, the lists that ask "whose reports".
        builder.HasIndex(x => new { x.UserId, x.OwnerType });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
