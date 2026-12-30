using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The suggestions (roadmap 1G.0 PR 5b, D14). One goes with its call: a call the agency's own period deletes takes its suggestion
/// with it, and a suggestion keeps no call. A call with a report is never deleted, so an accepted one stays. The row's version
/// (<c>RowVersion</c>) is what lets one of two accepts, or an accept and a newer message, win.
/// </summary>
public sealed class InterfaceSuggestionConfiguration : IEntityTypeConfiguration<InterfaceSuggestion>
{
    public void Configure(EntityTypeBuilder<InterfaceSuggestion> builder)
    {
        builder.ToTable("InterfaceSuggestions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        // Read by name without failing on one a later release stored (automatic acceptance, A26): see NameOrStandIn.
        builder.Property(x => x.Kind).HasConversion(new NameOrStandIn<InterfaceSuggestionKind>(InterfaceSuggestionKind.Unknown))
            .HasMaxLength(InterfaceSuggestion.KindMaxLength).IsRequired();
        builder.Property(x => x.Status).HasConversion(new NameOrStandIn<InterfaceSuggestionStatus>(InterfaceSuggestionStatus.Unknown))
            .HasMaxLength(InterfaceSuggestion.StatusMaxLength).IsRequired();
        builder.Property(x => x.Rejection).HasConversion(new NameOrStandIn<InterfaceSuggestionRejection>(InterfaceSuggestionRejection.AnotherReason))
            .HasMaxLength(InterfaceSuggestion.RejectionMaxLength);
        builder.Property(x => x.LastRefusal).HasConversion(new NameOrStandIn<InterfaceSuggestionRefusal>(InterfaceSuggestionRefusal.AnotherReason))
            .HasMaxLength(InterfaceSuggestion.RefusalMaxLength);
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceSuggestion.RecordTypeMaxLength);
        builder.Property(x => x.ProposedJson).IsRequired();
        // The default is for the version before, which writes the row without it.
        builder.Property(x => x.DraftTries).HasDefaultValue(0);
        // The column the release before PR 22 reads, with its failing converter: only names it knows are stored here (A26), which the
        // suggestion itself sees to. A newer reason's name is in LeftReason, plain text.
        builder.Property(x => x.NoDraftReason).HasConversion<string>().HasMaxLength(InterfaceSuggestion.NoDraftReasonMaxLength);
        builder.Property(x => x.LeftReason).HasMaxLength(InterfaceSuggestion.LeftReasonMaxLength);
        builder.Ignore(x => x.Reason);
        builder.Ignore(x => x.Proposed);
        builder.Ignore(x => x.IsOpen);

        builder.HasOne<CallForService>()
               .WithMany()
               .HasForeignKey(x => x.CallId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        // The queue, oldest first; and the suggestions of a call.
        builder.HasIndex(x => new { x.AgencyId, x.Status, x.MadeUtc });
        builder.HasIndex(x => x.CallId);
        // The drafts the engine is to make (D17): a few rows at a time, asked for every few seconds.
        builder.HasIndex(x => x.DraftDueUtc).HasFilter("\"DraftDueUtc\" IS NOT NULL");
        // The connection's latest acceptances, which its limits count before each act of the engine (PR 23, A16).
        builder.HasIndex(x => new { x.ConnectionId, x.AnsweredUtc });
        // The suggestions of a batch, which its count reads (PR 23, A28).
        builder.HasIndex(x => x.AcceptanceBatchId).HasFilter("\"AcceptanceBatchId\" IS NOT NULL");

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>Which message a report or a change to one came from (D15): one row an accepted suggestion, found by the record.</summary>
public sealed class InterfaceRecordSourceConfiguration : IEntityTypeConfiguration<InterfaceRecordSource>
{
    public void Configure(EntityTypeBuilder<InterfaceRecordSource> builder)
    {
        builder.ToTable("InterfaceRecordSources");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.RecordType).HasMaxLength(InterfaceRecordSource.RecordTypeMaxLength).IsRequired();
        builder.Property(x => x.ChangesJson).IsRequired();
        builder.Ignore(x => x.Changes);
        builder.Ignore(x => x.HasUnknownField);

        builder.HasOne<InterfaceSuggestion>()
               .WithMany()
               .HasForeignKey(x => x.SuggestionId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<InterfaceConnection>()
               .WithMany()
               .HasForeignKey(x => x.ConnectionId)
               .OnDelete(DeleteBehavior.Restrict);

        // "Accepting twice makes one record" (D15), whatever the code above it does.
        builder.HasIndex(x => x.SuggestionId).IsUnique();
        builder.HasIndex(x => new { x.RecordType, x.RecordId });

        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();
    }
}

/// <summary>
/// Stores one of our names as text and reads it back without failing (roadmap 1G.0 PR 22, automatic acceptance, A26). A name this release
/// does not know, which a later release wrote, reads as <paramref name="standIn"/>, a member the enum declares for that and nothing writes.
/// The stand-in is refused on the way to the database, so a row read with an unknown name is never saved back saying less than it did: a
/// save of another column of that row leaves the stored name as it is, since only changed columns are written.
/// </summary>
/// <remarks>
/// <c>HasConversion&lt;string&gt;()</c>, which these columns had, fails on an unknown name for every row of the query, so one such row broke a whole
/// page of the queue and every later message of its call.
/// </remarks>
public sealed class NameOrStandIn<TEnum>(TEnum standIn) : ValueConverter<TEnum, string>(
    value => Stored(value, standIn),
    stored => Read(stored, standIn))
    where TEnum : struct, Enum
{
    private static string Stored(TEnum value, TEnum standIn) =>
        EqualityComparer<TEnum>.Default.Equals(value, standIn) || !Enum.IsDefined(value)
            ? throw new InvalidOperationException($"{typeof(TEnum).Name}.{value} stands for a name this release does not know, and is never written.")
            : value.ToString();

    private static TEnum Read(string stored, TEnum standIn) =>
        Enum.TryParse<TEnum>(stored, ignoreCase: false, out var value) && Enum.IsDefined(value) && value.ToString() == stored
        && !EqualityComparer<TEnum>.Default.Equals(value, standIn)
            ? value
            : standIn;
}
