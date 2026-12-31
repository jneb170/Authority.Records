using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The interface engine's connections (roadmap 1G.0, D2): one row per agency's set-up of a connector, with its status and
/// agreement. Never deleted. The status and the agreement's kind of destination are stored by name, so a later value never
/// shifts what an older row says. Indexed by agency and status, which the connections list and, from PR 2, the workers read.
/// </summary>
public sealed class InterfaceConnectionConfiguration : IEntityTypeConfiguration<InterfaceConnection>
{
    public const string OneLiveStateSwitchIndex = "UX_InterfaceConnections_OneLiveStateSwitch";

    public void Configure(EntityTypeBuilder<InterfaceConnection> builder)
    {
        builder.ToTable("InterfaceConnections");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.ConnectorKey).HasMaxLength(InterfaceConnection.ConnectorKeyMaxLength).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(InterfaceConnection.NameMaxLength).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(InterfaceConnection.StatusMaxLength).IsRequired();
        builder.Property(x => x.AgreementOtherParty).HasMaxLength(InterfaceConnection.OtherPartyMaxLength);
        builder.Property(x => x.AgreementOtherPartyOri).HasMaxLength(9);
        builder.Property(x => x.AgreementDestinationKind).HasConversion<string>()
            .HasMaxLength(InterfaceConnection.DestinationKindMaxLength).IsRequired();
        builder.Property(x => x.AgreementKindConfirmedBy).HasMaxLength(InterfaceConnection.ConfirmedByMaxLength);
        builder.Ignore(x => x.Agreement);
        builder.Property(x => x.AcceptsAutomatically).HasDefaultValue(false);
        builder.Property(x => x.AcceptanceStopReason).HasMaxLength(InterfaceConnection.AcceptanceStopReasonMaxLength);
        // Defaults in the database too: the release before PR 23 adds a connection without naming these columns (A27).
        builder.Property(x => x.AcceptanceHourlyLimit).HasDefaultValue(InterfaceConnection.HourlyLimitDefault);
        builder.Property(x => x.AcceptanceOverruledLimit).HasDefaultValue(InterfaceConnection.OverruledLimitDefault);
        builder.Property(x => x.AcceptanceLimitsRevision).HasDefaultValue(0);
        // How large a file may be before a person confirms its count (PR 23, second part); the defaults, for a row the release before writes.
        builder.Property(x => x.AcceptsFilesOfAnySize).HasDefaultValue(false);
        builder.Property(x => x.LargestFileUnasked).HasDefaultValue(InterfaceConnection.LargestFileUnaskedDefault);
        builder.Property(x => x.FileRuleRevision).HasDefaultValue(0);
        builder.Ignore(x => x.AcceptanceIsStopped);

        builder.HasMany(x => x.Changes)
               .WithOne()
               .HasForeignKey(c => c.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Changes).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.AgencyId, x.Status });

        // The connector's kind of system (roadmap 1G.1, D33), with a default for a row the release before adds: it has no connector of the kind the index is about.
        builder.Property(x => x.SystemKind).HasConversion<string>().HasMaxLength(InterfaceConnection.SystemKindMaxLength)
            .HasDefaultValue(InterfaceSystemKind.Unspecified).IsRequired();
        builder.Property(x => x.DeviceName).HasMaxLength(Modules.Records.Domain.Entities.Lookups.Lookup.DeviceNameMaxLength);
        // One live connection to the state's switch for an agency, so which switch is asked is never decided at the ask.
        builder.HasIndex(x => x.AgencyId).IsUnique()
            .HasFilter("\"SystemKind\" = 'StateSwitch' AND \"Status\" = 'Live'")
            .HasDatabaseName(OneLiveStateSwitchIndex);

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// A connection's history (D2): rows added by the connection's own methods, never changed or deleted. Read newest first for
/// one connection of one agency, by the connection's version each change made: one row per version.
/// </summary>
public sealed class InterfaceConnectionChangeConfiguration : IEntityTypeConfiguration<InterfaceConnectionChange>
{
    public void Configure(EntityTypeBuilder<InterfaceConnectionChange> builder)
    {
        builder.ToTable("InterfaceConnectionChanges");
        builder.HasKey(x => x.Id);
        // Set by the connection, so a row reached through its collection is added, never taken for an existing one.
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(InterfaceConnectionChangeKinds.MaxLength).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(InterfaceConnectionChange.SummaryMaxLength).IsRequired();
        builder.HasIndex(x => new { x.AgencyId, x.ConnectionId, x.ConnectionVersion }).IsUnique()
            .HasDatabaseName("IX_InterfaceConnectionChanges_Agency_Connection_Version");
    }
}

/// <summary>
/// A connection's rules by kind of incoming data (roadmap 1G.0 PR 22, automatic acceptance, A2): one row a connection and kind, written
/// only by the connection's own methods. The kind and the position are plain text, read by name without a converter: a later release may
/// store one this release does not know, and this one must still start (A27).
/// </summary>
public sealed class InterfaceConnectionAcceptanceConfiguration : IEntityTypeConfiguration<InterfaceConnectionAcceptance>
{
    public void Configure(EntityTypeBuilder<InterfaceConnectionAcceptance> builder)
    {
        builder.ToTable("InterfaceConnectionAcceptances");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(InterfaceConnectionAcceptance.KindMaxLength).IsRequired();
        builder.Property(x => x.Position).HasMaxLength(InterfaceConnectionAcceptance.PositionMaxLength).IsRequired();
        builder.Property(x => x.OptionsJson).HasMaxLength(InterfaceConnectionAcceptance.OptionsMaxLength).IsRequired();
        builder.Property(x => x.CarriedOverFrom).HasMaxLength(InterfaceAcceptanceCarriedOver.MaxLength);
        builder.Property(x => x.ProposedPosition).HasMaxLength(InterfaceConnectionAcceptance.PositionMaxLength);
        builder.Property(x => x.ProposedOptionsJson).HasMaxLength(InterfaceConnectionAcceptance.OptionsMaxLength);
        builder.Ignore(x => x.PositionNow);
        builder.Ignore(x => x.IsOn);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ConnectionId, x.Kind }).IsUnique();
    }
}

public sealed class InterfaceAcceptanceDecisionConfiguration : IEntityTypeConfiguration<InterfaceAcceptanceDecision>
{
    public void Configure(EntityTypeBuilder<InterfaceAcceptanceDecision> builder)
    {
        builder.ToTable("InterfaceAcceptanceDecisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(InterfaceConnectionAcceptance.KindMaxLength).IsRequired();
        builder.Property(x => x.Position).HasMaxLength(InterfaceConnectionAcceptance.PositionMaxLength).IsRequired();
        builder.Property(x => x.Outcome).HasMaxLength(InterfaceAcceptanceOutcomes.MaxLength).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(InterfaceAcceptanceDecision.ReasonMaxLength);
        builder.Property(x => x.PersonDid).HasMaxLength(InterfaceAcceptancePersonDid.MaxLength);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
        // It goes when its suggestion goes: a court order that takes the suggestion takes what was decided about it.
        builder.HasOne<InterfaceSuggestion>()
               .WithMany()
               .HasForeignKey(x => x.SuggestionId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.ConnectionId, x.DecidedUtc });
    }
}

/// <summary>
/// What is accepted together by its count (roadmap 1G.0 PR 23, automatic acceptance, A28). Suggestions, messages and decisions name it by a plain id:
/// it is never deleted, and it holds nothing of them. Its names are plain text, read without a converter (A26).
/// </summary>
public sealed class InterfaceAcceptanceBatchConfiguration : IEntityTypeConfiguration<InterfaceAcceptanceBatch>
{
    public void Configure(EntityTypeBuilder<InterfaceAcceptanceBatch> builder)
    {
        builder.ToTable("InterfaceAcceptanceBatches");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Origin).HasMaxLength(InterfaceAcceptanceBatchOrigins.MaxLength).IsRequired();
        builder.Property(x => x.LetThrough).HasMaxLength(InterfaceAcceptanceLetThrough.MaxLength);
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.Ignore(x => x.IsLetThroughWhole);

        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ConnectionId, x.MadeUtc });
    }
}
