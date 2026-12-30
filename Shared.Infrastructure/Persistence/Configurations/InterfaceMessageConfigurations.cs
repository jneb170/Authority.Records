using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The interface engine's message store (roadmap 1G.0, D8, D9, D32): one row per message, kept after its content is gone.
/// The direction, outcome and held cause are stored by name, so a later value never shifts what an older row says.
/// </summary>
/// <remarks>
/// A source's own identifier is unique per connection and mode (test or live), never across connections (D8): two agencies
/// on one dispatch centre never collide, and a test message's identifier never swallows a live one. The worker claims from
/// the waiting messages in the order received (a partial index on PostgreSQL), and looks for a repeat by the content's
/// keyed digest on the same connection.
/// </remarks>
public sealed class InterfaceMessageConfiguration : IEntityTypeConfiguration<InterfaceMessage>
{
    public void Configure(EntityTypeBuilder<InterfaceMessage> builder)
    {
        builder.ToTable("InterfaceMessages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Direction).HasConversion<string>().HasMaxLength(InterfaceMessage.DirectionMaxLength).IsRequired();
        builder.Property(x => x.MessageTypeKey).HasMaxLength(InterfaceMessage.MessageTypeKeyMaxLength).IsRequired();
        builder.Property(x => x.SourceMessageId).HasMaxLength(InterfaceMessage.SourceMessageIdMaxLength);
        builder.Property(x => x.ContentDigest).HasMaxLength(InterfaceMessage.DigestLength);
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(InterfaceMessage.OutcomeMaxLength).IsRequired();
        builder.Property(x => x.HeldCause).HasConversion<string>().HasMaxLength(InterfaceMessage.HeldCauseMaxLength).IsRequired();
        builder.Property(x => x.OutcomeReason).HasMaxLength(InterfaceMessage.ReasonMaxLength);
        builder.Property(x => x.Summary).HasMaxLength(InterfaceMessage.SummaryMaxLength);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.AttemptHistory)
               .WithOne()
               .HasForeignKey(a => a.MessageId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.AttemptHistory).HasField("_attempts").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.ConnectionId, x.TestMode, x.SourceMessageId })
               .IsUnique()
               .HasFilter("\"SourceMessageId\" IS NOT NULL")
               .HasDatabaseName("IX_InterfaceMessages_Connection_Mode_SourceMessageId");
        builder.HasIndex(x => new { x.ConnectionId, x.ContentDigest })
               .HasDatabaseName("IX_InterfaceMessages_Connection_Digest");
        builder.HasIndex(x => new { x.ReceivedUtc, x.Id })
               .HasFilter("\"Outcome\" = 'Waiting'")
               .HasDatabaseName("IX_InterfaceMessages_Waiting");
        builder.HasIndex(x => new { x.AgencyId, x.ReceivedUtc });
        // What needs a person, for the monitor's groups and the alert every page's menu reads (PR 9): few of the agency's messages.
        builder.HasIndex(x => new { x.AgencyId, x.ReceivedUtc }, "IX_InterfaceMessages_NeedsPerson")
               .HasFilter("\"Outcome\" IN ('Held', 'Failed')");
        // The messages of an acceptance batch, asked whether any still waits (1G.0 PR 23, A28).
        builder.HasIndex(x => x.AcceptanceBatchId).HasFilter("\"AcceptanceBatchId\" IS NOT NULL");
        builder.HasIndex(x => x.BatchId)
               .HasFilter("\"BatchId\" IS NOT NULL")
               .HasDatabaseName("IX_InterfaceMessages_Batch");

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// A message's tries (D9): rows added by the message's own methods, never changed, numbered by try. The index on the message
/// and number is not unique: the message's row version, which every try's claim moves, keeps two tries from writing one number.
/// </summary>
public sealed class InterfaceMessageAttemptConfiguration : IEntityTypeConfiguration<InterfaceMessageAttempt>
{
    public void Configure(EntityTypeBuilder<InterfaceMessageAttempt> builder)
    {
        builder.ToTable("InterfaceMessageAttempts");
        builder.HasKey(x => x.Id);
        // Set by the message, so a row reached through its collection is added, never taken for an existing one.
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Result).HasConversion<string>().HasMaxLength(InterfaceMessageAttempt.ResultMaxLength).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(InterfaceMessage.ReasonMaxLength);
        builder.HasIndex(x => new { x.MessageId, x.Number });
    }
}

/// <summary>
/// A received message's content (D32), encrypted by the field protector and bound to its message. One row per message at
/// most, deleted with it (a test-mode message, D4) or before it (the agency's content period).
/// </summary>
public sealed class InterfaceMessageContentConfiguration : IEntityTypeConfiguration<InterfaceMessageContent>
{
    public void Configure(EntityTypeBuilder<InterfaceMessageContent> builder)
    {
        builder.ToTable("InterfaceMessageContents");
        builder.HasKey(x => x.MessageId);
        builder.Property(x => x.MessageId).ValueGeneratedNever();
        builder.Property(x => x.Protected).IsRequired();
        builder.HasOne<InterfaceMessage>()
               .WithOne()
               .HasForeignKey<InterfaceMessageContent>(x => x.MessageId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.AgencyId, x.StoredUtc });
    }
}
