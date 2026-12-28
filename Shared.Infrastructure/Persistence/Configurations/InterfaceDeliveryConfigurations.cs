using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The versions of the rules that say what a connection is sent (roadmap 1G.0 PR 12b, D26): numbered in a series per connection and message
/// type (unique), as its mappings are. The database keeps one live version and one draft of each, whatever two requests at once do.
/// </summary>
public sealed class InterfaceRuleConfiguration : IEntityTypeConfiguration<InterfaceRule>
{
    public void Configure(EntityTypeBuilder<InterfaceRule> builder)
    {
        builder.ToTable("InterfaceRules");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(InterfaceRule.StatusMaxLength).IsRequired();
        builder.Property(x => x.Trigger).HasMaxLength(InterfaceRule.TriggerMaxLength).IsRequired();
        builder.Property(x => x.HeldBackFieldKeys).HasMaxLength(InterfaceRule.FieldsMaxLength);
        builder.Ignore(x => x.HeldBackFields);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ConnectionId, x.MessageTypeKey, x.Number })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceRules_Connection_Type_Number");
        builder.HasIndex(x => new { x.ConnectionId, x.MessageTypeKey, x.Status })
               .IsUnique()
               .HasFilter("\"Status\" IN ('Draft', 'Live')")
               .HasDatabaseName("IX_InterfaceRules_Connection_Type_Open");
        // Every save of an arrest asks which rules are live.
        builder.HasIndex(x => new { x.JurisdictionId, x.Status });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// Where each record stands with each connection (roadmap 1G.0 PR 12b, D21): one row per connection, message type and record (unique), found
/// by what is due. It names the record by type and id and no foreign key, as the ledger does. The row version decides between two workers.
/// </summary>
public sealed class InterfaceSendStateConfiguration : IEntityTypeConfiguration<InterfaceSendState>
{
    /// <summary>A keyed digest as <c>IFieldProtector.DigestAsync</c> writes it.</summary>
    private const int DigestMaxLength = 64;

    public void Configure(EntityTypeBuilder<InterfaceSendState> builder)
    {
        builder.ToTable("InterfaceSendStates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceSendState.RecordTypeMaxLength).IsRequired();
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(InterfaceSendState.OutcomeMaxLength).IsRequired();
        builder.Property(x => x.LastCause).HasConversion<string>().HasMaxLength(InterfaceSendState.CauseMaxLength).IsRequired();
        builder.Property(x => x.LastReason).HasMaxLength(InterfaceSendState.ReasonMaxLength);
        builder.Property(x => x.SentReference).HasMaxLength(InterfaceSendState.ReferenceMaxLength);
        builder.Property(x => x.PendingDigest).HasMaxLength(DigestMaxLength);
        builder.Property(x => x.SentDigest).HasMaxLength(DigestMaxLength);
        builder.Property(x => x.RefusedDigest).HasMaxLength(DigestMaxLength);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ConnectionId, x.MessageTypeKey, x.RecordType, x.RecordId })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceSendStates_Connection_Type_Record");
        // The worker's question every few seconds: what is due, oldest first.
        builder.HasIndex(x => new { x.ConnectionId, x.DueSinceUtc })
               .HasFilter("\"DueSinceUtc\" IS NOT NULL")
               .HasDatabaseName("IX_InterfaceSendStates_Due");
        // The alert's question on every page: what failed and waits for a person.
        builder.HasIndex(x => new { x.ConnectionId, x.OutcomeUtc })
               .HasFilter("\"Outcome\" = 'Failed' AND \"DueSinceUtc\" IS NULL")
               .HasDatabaseName("IX_InterfaceSendStates_Failed");
        // An order that removes the record finds its rows by it (3.3).
        builder.HasIndex(x => x.RecordId);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// What another system says of a record it was sent (roadmap 1G.0 PR 13b, D24): one row per connection, record and kind (unique), read with its record. It names
/// the record by type and id and no foreign key, as the send state does.
/// </summary>
public sealed class InterfaceOutsideReferenceConfiguration : IEntityTypeConfiguration<InterfaceOutsideReference>
{
    public void Configure(EntityTypeBuilder<InterfaceOutsideReference> builder)
    {
        builder.ToTable("InterfaceOutsideReferences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.RecordType).HasMaxLength(InterfaceOutsideReference.RecordTypeMaxLength).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(InterfaceOutsideReference.KindMaxLength).IsRequired();
        builder.Property(x => x.Value).HasMaxLength(InterfaceOutsideReference.ValueMaxLength).IsRequired();

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        // The record first: its page reads all that is said of it, and an order that removes it finds its rows by it (3.3).
        builder.HasIndex(x => new { x.RecordId, x.ConnectionId, x.Kind })
               .IsUnique()
               .HasDatabaseName("IX_InterfaceOutsideReferences_Record_Connection_Kind");

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// Whether each connection's other system answers (roadmap 1G.0 PR 12b, D27): one row per connection, made by its first failure. Its own count of
/// changes decides between two tries that end at once.
/// </summary>
public sealed class InterfaceConnectionHealthConfiguration : IEntityTypeConfiguration<InterfaceConnectionHealth>
{
    public void Configure(EntityTypeBuilder<InterfaceConnectionHealth> builder)
    {
        builder.ToTable("InterfaceConnectionHealth");
        builder.HasKey(x => x.ConnectionId);
        builder.Property(x => x.ConnectionId).ValueGeneratedNever();
        builder.Property(x => x.Cause).HasConversion<string>().HasMaxLength(InterfaceSendState.CauseMaxLength).IsRequired();
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasOne<InterfaceConnection>()
               .WithOne()
               .HasForeignKey<InterfaceConnectionHealth>(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The secret each connection signs what it sends with (roadmap 1G.0 PR 13, D30), encrypted: one row per connection, replaced in place.</summary>
public sealed class InterfaceSigningSecretConfiguration : IEntityTypeConfiguration<InterfaceSigningSecret>
{
    public void Configure(EntityTypeBuilder<InterfaceSigningSecret> builder)
    {
        builder.ToTable("InterfaceSigningSecrets");
        builder.HasKey(x => x.ConnectionId);
        builder.Property(x => x.ConnectionId).ValueGeneratedNever();
        builder.Property(x => x.Protected).IsRequired();
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasOne<InterfaceConnection>()
               .WithOne()
               .HasForeignKey<InterfaceSigningSecret>(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// What each message sent to another system said (roadmap 1G.0 PR 12b, D9, D32), encrypted: one row per message (unique), found by its record for
/// an order and by its date for the cleaner. It names its record and its message by id and no foreign key, as the ledger does.
/// </summary>
public sealed class InterfaceSentContentConfiguration : IEntityTypeConfiguration<InterfaceSentContent>
{
    public void Configure(EntityTypeBuilder<InterfaceSentContent> builder)
    {
        builder.ToTable("InterfaceSentContents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceLedgerEntry.RecordTypeMaxLength).IsRequired();
        builder.Property(x => x.Protected).IsRequired();
        builder.HasIndex(x => x.MessageId).IsUnique();
        builder.HasIndex(x => x.RecordId);
        builder.HasIndex(x => new { x.AgencyId, x.HandedOverUtc });
    }
}
