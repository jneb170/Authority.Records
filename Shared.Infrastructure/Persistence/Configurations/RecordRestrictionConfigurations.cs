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

/// <summary>The restrictions people applied and lifted (roadmap 1.3, PR 4c): the ledger, never deleted.</summary>
public sealed class RecordRestrictionConfiguration : IEntityTypeConfiguration<RecordRestriction>
{
    public void Configure(EntityTypeBuilder<RecordRestriction> builder)
    {
        builder.ToTable("RecordRestrictionLedger");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(RecordRestriction.ReasonMaxLength).IsRequired();
        builder.Property(x => x.LiftReason).HasMaxLength(RecordRestriction.ReasonMaxLength);
        // Two people lifting the same entry at once: the second update finds it lifted and is a conflict (409), so the
        // ledger keeps who lifted it first and why.
        builder.Property(x => x.LiftedAtUtc).IsConcurrencyToken();
        builder.Ignore(x => x.IsActive);
        builder.Ignore(x => x.Flag);
        builder.HasIndex(x => x.RecordId);
        // One active entry per record and category: applying a category the record carries is refused, and two people
        // applying it at once collide here and the second is told to read the record again.
        builder.HasIndex(x => new { x.RecordId, x.Category }).IsUnique().HasFilter("\"LiftedAtUtc\" IS NULL");
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}

/// <summary>Restricted records' access lists (roadmap 1.3, PR 4c): a user or a unit per row.</summary>
public sealed class RecordAccessListEntryConfiguration : IEntityTypeConfiguration<RecordAccessListEntry>
{
    public void Configure(EntityTypeBuilder<RecordAccessListEntry> builder)
    {
        builder.ToTable("RecordAccessListEntries", t =>
            t.HasCheckConstraint("CK_RecordAccessListEntries_UserOrUnit", "(\"UserId\" IS NULL) <> (\"UnitId\" IS NULL)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // The visibility rule's EXISTS looks a unit up by record; the list is read whole by record. Each user and unit is
        // on a list once, so two people changing it at once collide and the second is told to read it again.
        builder.HasIndex(x => new { x.RecordId, x.UnitId }).IsUnique().HasFilter("\"UnitId\" IS NOT NULL");
        builder.HasIndex(x => new { x.RecordId, x.UserId }).IsUnique().HasFilter("\"UserId\" IS NOT NULL");
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
        // Null (every category) for an entry a person set and for every entry before unit defaults (PR 4c, third part).
        builder.Property(x => x.LimitedTo);
    }
}

/// <summary>Names that are only a juvenile subject (roadmap 1.3, D15): a row per such name and record it is on.</summary>
public sealed class JuvenileOnlyNameRecordConfiguration : IEntityTypeConfiguration<JuvenileOnlyNameRecord>
{
    public void Configure(EntityTypeBuilder<JuvenileOnlyNameRecord> builder)
    {
        builder.ToTable("JuvenileOnlyNameRecords");
        // The visibility rule's EXISTS looks a name up by its id, then the user's grants by the row's record.
        builder.HasKey(x => new { x.NameId, x.RecordId });
        builder.Property(x => x.RecordType).HasMaxLength(20).IsRequired();
        // The stamper finds the names a record's change may concern by the record.
        builder.HasIndex(x => x.RecordId);
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });
    }
}
