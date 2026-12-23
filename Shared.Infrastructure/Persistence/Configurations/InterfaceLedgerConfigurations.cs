using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The ledger of what left the agency through a connection and what was held back (roadmap 1G.0 PR 12a, D33, D38). Rows are added
/// and never changed, but for the other system's answer about a message handed over (PR 12b). It outlives a message's row and content, so <c>MessageId</c> is an id and no foreign key.
/// </summary>
public sealed class InterfaceLedgerEntryConfiguration : IEntityTypeConfiguration<InterfaceLedgerEntry>
{
    /// <summary>The longest name of an outcome that a column holds.</summary>
    private const int OutcomeMaxLength = 16;

    public void Configure(EntityTypeBuilder<InterfaceLedgerEntry> builder)
    {
        builder.ToTable("InterfaceLedgerEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Party).HasMaxLength(InterfaceLedgerEntry.PartyMaxLength).IsRequired();
        builder.Property(x => x.PartyOri).HasMaxLength(InterfaceLedgerEntry.OriMaxLength);
        builder.Property(x => x.DestinationKind).HasConversion<string>().HasMaxLength(InterfaceConnection.DestinationKindMaxLength).IsRequired();
        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceLedgerEntry.RecordTypeMaxLength).IsRequired();
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(OutcomeMaxLength).IsRequired();
        builder.Property(x => x.ReleaseTable).HasMaxLength(InterfaceReleaseTable.NameMaxLength);
        builder.Property(x => x.ReasonNames).HasMaxLength(InterfaceLedgerEntry.ReasonsMaxLength);
        builder.Property(x => x.ChangeNames).HasMaxLength(InterfaceLedgerEntry.ReasonsMaxLength);
        builder.Property(x => x.FieldKeys).HasMaxLength(InterfaceLedgerEntry.FieldsMaxLength);
        builder.Ignore(x => x.Reasons);
        builder.Ignore(x => x.Changes);
        builder.Ignore(x => x.Fields);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.People)
               .WithOne()
               .HasForeignKey(p => p.EntryId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.People).UsePropertyAccessMode(PropertyAccessMode.Field);

        // The list, newest first; and a record's entries: its last on a connection, and an order's copies that left.
        builder.HasIndex(x => new { x.AgencyId, x.AtUtc });
        builder.HasIndex(x => new { x.RecordId, x.ConnectionId, x.AtUtc });
    }
}

/// <summary>The people of the name index a message that left named (D32): found by the person, for an order about them.</summary>
public sealed class InterfaceLedgerPersonConfiguration : IEntityTypeConfiguration<InterfaceLedgerPerson>
{
    public void Configure(EntityTypeBuilder<InterfaceLedgerPerson> builder)
    {
        builder.ToTable("InterfaceLedgerPeople");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasIndex(x => new { x.EntryId, x.NameId }).IsUnique();
        builder.HasIndex(x => x.NameId);
    }
}
