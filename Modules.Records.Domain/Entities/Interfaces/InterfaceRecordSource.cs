using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>The fields of a report a suggestion can fill or change (roadmap 1G.0, D13): what a report takes from its call.</summary>
public enum InterfaceReportField
{
    /// <summary>
    /// A field a later release wrote, which this one does not know (automatic acceptance, A26). A source row that names one can be read and
    /// listed; its undo is refused here, and the stand-in is never written.
    /// </summary>
    Unknown = 0,

    /// <summary>The report's call number (<c>CFSNum</c>).</summary>
    CallNumber = 1,

    /// <summary>When it was reported: when dispatch received the call.</summary>
    ReportedOn,

    /// <summary>Its place in the location index, which the reviewer chose for the call's address.</summary>
    Location,
}

/// <summary>What an accept changed on a report: the field, what it held and what the accept wrote (D16).</summary>
public sealed record InterfaceFieldChange(InterfaceReportField Field, string? Before, string? After);

/// <summary>
/// Which message a report, or a change to one, came from (roadmap 1G.0, D15): the connection and the message, beside the person
/// who accepted it, written in the same save as the report's own change. The report's history shows it. It is not part of what
/// the report says: it is only ever saved with a change to the report, so the review freeze refuses or allows the two together.
/// An engine worker writes one only with the draft it makes for an officer, or the change it makes on a connection that accepts by itself
/// (D17, D24).
/// </summary>
/// <remarks>
/// For a change it keeps what the fields held before and what the accept wrote, which is what undoing it puts back, and only
/// while the report still holds what was written (D16). One row an accepted suggestion (a unique index): a second record of the
/// same suggestion cannot be saved.
/// </remarks>
public sealed class InterfaceRecordSource : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int RecordTypeMaxLength = InterfaceSuggestion.RecordTypeMaxLength;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string RecordType { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }

    /// <summary>True when the report was made from the message; false when it was changed from it.</summary>
    public bool MadeRecord { get; private set; }

    public Guid ConnectionId { get; private set; }
    public Guid MessageId { get; private set; }
    public Guid SuggestionId { get; private set; }

    /// <summary>What a change wrote, as JSON (<see cref="Changes"/>); empty for a report it made.</summary>
    public string ChangesJson { get; private set; } = "[]";

    /// <summary>
    /// Who accepted it; <see cref="Guid.Empty"/> when nobody did, and the engine made the draft (<see cref="DraftedForUserId"/>) or the change.
    /// </summary>
    public Guid AcceptedByUserId { get; private set; }
    public DateTime AcceptedUtc { get; private set; }
    public Guid? UndoneByUserId { get; private set; }
    public DateTime? UndoneUtc { get; private set; }

    /// <summary>The officer the engine made the draft for (D17); null for what a person accepted.</summary>
    public Guid? DraftedForUserId { get; private set; }

    private InterfaceRecordSource() { } // EF Core materialization.

    public IReadOnlyList<InterfaceFieldChange> Changes =>
        JsonSerializer.Deserialize<List<InterfaceFieldChange>>(ChangesJson, Json) ?? [];

    /// <summary>The source of what <paramref name="suggestion"/>, accepted in this save, made or changed.</summary>
    public static InterfaceRecordSource Of(InterfaceSuggestion suggestion, IReadOnlyList<InterfaceFieldChange> changes)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        if (suggestion is not { Status: InterfaceSuggestionStatus.Accepted, RecordType: { } type, RecordId: { } recordId, AnsweredUtc: { } at }
            || (suggestion is { Kind: InterfaceSuggestionKind.NewReport, AnsweredByUserId: null, DraftedForUserId: null }))
            throw new ArgumentException("A record comes from an accepted suggestion.", nameof(suggestion));
        var made = suggestion.Kind == InterfaceSuggestionKind.NewReport;
        var by = suggestion.AnsweredByUserId ?? Guid.Empty;
        var source = new InterfaceRecordSource
        {
            Id = Guid.NewGuid(),
            JurisdictionId = suggestion.JurisdictionId,
            AgencyId = suggestion.AgencyId,
            RecordType = type,
            RecordId = recordId,
            MadeRecord = made,
            ConnectionId = suggestion.ConnectionId,
            MessageId = suggestion.MessageId,
            SuggestionId = suggestion.Id,
            ChangesJson = JsonSerializer.Serialize(changes, Json),
            AcceptedByUserId = by,
            AcceptedUtc = at,
            DraftedForUserId = suggestion.DraftedForUserId,
        };
        source.AddDomainEvent(new InterfaceSuggestionAppliedDomainEvent(
            source.Id, recordId, suggestion.Id, suggestion.ConnectionId, suggestion.MessageId, suggestion.JurisdictionId, suggestion.AgencyId, by,
            made, [.. changes.Select(c => c.Field.ToString())], suggestion.DraftedForUserId));
        return source;
    }

    /// <summary>The refusal of an undo of what a later release wrote.</summary>
    public const string NewerReleaseCode = "interface.suggestion.newer-release";

    /// <summary>True when a later release wrote a field this one does not know: it cannot be put back here.</summary>
    public bool HasUnknownField => Changes.Any(c => c.Field == InterfaceReportField.Unknown);

    /// <summary>Refused when a later release wrote something this one cannot put back (A26).</summary>
    public void EnsureCanBeUndoneHere()
    {
        if (HasUnknownField)
            throw new DomainException(NewerReleaseCode,
                "This change was made by a newer version of the software, and this one cannot put it back. Change the report by hand, or undo it after the upgrade.");
    }

    /// <summary>What it wrote was put back, or the draft it made was deleted (D16).</summary>
    public void MarkUndone(Guid userId, DateTime nowUtc)
    {
        if (UndoneUtc is not null)
            throw new DomainException("interface.suggestion.not-accepted", "Only an accepted suggestion can be undone.");
        EnsureCanBeUndoneHere();
        UndoneByUserId = userId;
        UndoneUtc = nowUtc;
        AddDomainEvent(new InterfaceSuggestionUndoneDomainEvent(
            Id, RecordId, SuggestionId, ConnectionId, JurisdictionId, AgencyId, userId, MadeRecord, [.. Changes.Select(c => c.Field.ToString())]));
    }

    /// <summary>Never deleted by a person: it goes with the report.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.source.never-deleted", "Where a report came from is never deleted on its own.");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new ReportFieldConverter() },
    };

    /// <summary>
    /// A field by its name, as the releases before wrote it. A name this release does not know, a later release's, reads as
    /// <see cref="InterfaceReportField.Unknown"/> without failing (A26); the stand-in itself is never written, so no row is saved back
    /// saying less than it did.
    /// </summary>
    private sealed class ReportFieldConverter : System.Text.Json.Serialization.JsonConverter<InterfaceReportField>
    {
        public override InterfaceReportField Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number)
                return reader.TryGetInt32(out var number) && Enum.IsDefined((InterfaceReportField)number) ? (InterfaceReportField)number : InterfaceReportField.Unknown;
            var name = reader.GetString();
            return Enum.TryParse<InterfaceReportField>(name, ignoreCase: true, out var field) && Enum.IsDefined(field)
                   && string.Equals(field.ToString(), name, StringComparison.OrdinalIgnoreCase)
                ? field
                : InterfaceReportField.Unknown;
        }

        public override void Write(Utf8JsonWriter writer, InterfaceReportField value, JsonSerializerOptions options)
        {
            if (value == InterfaceReportField.Unknown || !Enum.IsDefined(value))
                throw new InvalidOperationException("A stand-in for a field this release does not know is never written.");
            writer.WriteStringValue(value.ToString());
        }
    }
}
