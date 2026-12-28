using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>Holds that keep a field contact past its retention period (roadmap 1.17, D19).</summary>
public sealed class FieldContactHoldConfiguration : IEntityTypeConfiguration<FieldContactHold>
{
    public void Configure(EntityTypeBuilder<FieldContactHold> builder)
    {
        builder.ToTable("FieldContactHolds");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Reason).HasMaxLength(FieldContact.ReasonMaxLength).IsRequired();
        builder.Property(x => x.ReleaseReason).HasMaxLength(FieldContact.ReasonMaxLength);
        // Two people releasing one hold at once: the second is told that it changed.
        builder.Property(x => x.ReleasedAtUtc).IsConcurrencyToken();

        builder.HasOne<FieldContact>().WithMany().HasForeignKey(x => x.FieldContactId).OnDelete(DeleteBehavior.Restrict);

        // The rule of who sees a contact asks for the holds in force of one (WhereVisibleTo); the retention queue for the agency's.
        builder.HasIndex(x => new { x.FieldContactId, x.ReviewOn }).HasFilter("\"ReleasedAtUtc\" IS NULL");
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>
/// The contacts tied to a report that is not deleted (roadmap 1.17, D19), read from the tables themselves: a query of the reports
/// would go through the reader's own filters, and a contact would then look unheld to whoever may not see the report that holds it.
/// </summary>
public sealed class FieldContactLiveLinkConfiguration : IEntityTypeConfiguration<FieldContactLiveLink>
{
    public void Configure(EntityTypeBuilder<FieldContactLiveLink> builder)
    {
        builder.HasNoKey();
        builder.ToSqlQuery(
            "SELECT l.\"FieldContactId\" FROM \"FieldContactLinks\" AS l WHERE "
            + "(l.\"RecordType\" = 'Incident' AND EXISTS (SELECT 1 FROM \"Incidents\" AS i WHERE i.\"Id\" = l.\"RecordId\" AND NOT i.\"IsDeleted\")) OR "
            + "(l.\"RecordType\" = 'Arrest' AND EXISTS (SELECT 1 FROM \"Arrests\" AS a WHERE a.\"Id\" = l.\"RecordId\" AND NOT a.\"IsDeleted\")) OR "
            + "(l.\"RecordType\" = 'Citation' AND EXISTS (SELECT 1 FROM \"Citations\" AS c WHERE c.\"Id\" = l.\"RecordId\" AND NOT c.\"IsDeleted\"))");
    }
}
