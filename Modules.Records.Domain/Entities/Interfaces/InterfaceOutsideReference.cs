using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>What another system says of a record of ours. Stored by name; a new one goes at the end.</summary>
public enum InterfaceReferenceKind
{
    /// <summary>The number the jail has the person under.</summary>
    BookingNumber = 1,

    /// <summary>Whether the jail holds the person, by <see cref="JailCustodyStatuses"/>.</summary>
    CustodyStatus,
}

/// <summary>Where a person stands with a jail, as its system says it (roadmap 1G.0 PR 13b): our codes, in our contract, with the words they are shown by.</summary>
public static class JailCustodyStatuses
{
    public const string InCustody = "in-custody", TemporarilyOut = "temporarily-out", Transferred = "transferred", Released = "released",
        NotAccepted = "not-accepted";

    /// <summary>Every status and its words, in the order the contract lists them.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (InCustody, "In custody"),
        (TemporarilyOut, "Out for now (court, hospital)"),
        (Transferred, "Transferred to another jail"),
        (Released, "Released"),
        (NotAccepted, "Not accepted by the jail"),
    ];

    public static bool IsKnown(string? code) => All.Any(s => s.Code == code);

    public static string LabelOf(string code) => All.FirstOrDefault(s => s.Code == code).Label ?? code;

    /// <summary>The jail has taken the person in, whatever became of them since: only a person it turned away was never booked.</summary>
    public static bool SaysBooked(string code) => code != NotAccepted;
}

/// <summary>
/// What another system says of a record of ours (roadmap 1G.0 PR 13b, D24): one row per connection, record and kind, with when it was so and the
/// message that said it. It is shown on the record beside its source, and is no field of the record: nothing of ours is changed by it, and no
/// lock, review or approval is asked.
/// </summary>
/// <remarks>
/// <para>
/// The newest wins, by the other system's own time and not by the order the messages came in. What it said before is not kept.
/// </para>
/// <para>
/// It raises no event, so the audit trail has no row that says which record it was put beside: the trail has a row for each message received (PR 11), and one
/// more for those that were used would tell its reader which were dropped, and a record that a court took is why one is. The row itself names the message.
/// </para>
/// <para>
/// It is made only for a record the same connection was sent (<see cref="InterfaceSendState"/>), so a connection can say nothing of a record it was
/// never told of. It goes with its record. A value is held to a form that a name or a sentence does not have.
/// </para>
/// </remarks>
public sealed class InterfaceOutsideReference : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int RecordTypeMaxLength = InterfaceLedgerEntry.RecordTypeMaxLength;
    public const int KindMaxLength = 32;
    public const int ValueMaxLength = 64;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }
    public InterfaceReferenceKind Kind { get; private set; }
    public string Value { get; private set; } = string.Empty;

    /// <summary>When it was so, by the other system's clock; for what came in the answer to a message of ours, when the answer came.</summary>
    public DateTime AsOfUtc { get; private set; }

    /// <summary>The message that said it: one of theirs, or the one of ours whose answer it came in.</summary>
    public Guid MessageId { get; private set; }

    /// <summary>When we were told.</summary>
    public DateTime ReceivedUtc { get; private set; }

    private InterfaceOutsideReference() { } // EF Core materialization.

    /// <summary>What <paramref name="state"/>'s connection says of its record for the first time.</summary>
    public static InterfaceOutsideReference Of(
        InterfaceSendState state, InterfaceReferenceKind kind, string value, DateTime asOfUtc, Guid messageId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Enum.IsDefined(kind))
            throw new ArgumentException("Not a kind of outside reference.", nameof(kind));
        if (state.Messages == 0)
            throw new ArgumentException("A connection says something only of a record it was sent.", nameof(state));
        var reference = new InterfaceOutsideReference
        {
            Id = Guid.NewGuid(),
            JurisdictionId = state.JurisdictionId,
            AgencyId = state.AgencyId,
            ConnectionId = state.ConnectionId,
            RecordType = state.RecordType,
            RecordId = state.RecordId,
            Kind = kind,
        };
        reference.Take(value, asOfUtc, messageId, nowUtc);
        return reference;
    }

    /// <summary>
    /// The other system says it again, or says something else. False, and nothing changes, when that is older than what is held, or the same with the
    /// same time.
    /// </summary>
    public bool Say(string value, DateTime asOfUtc, Guid messageId, DateTime nowUtc)
    {
        if (asOfUtc < AsOfUtc || (asOfUtc == AsOfUtc && value == Value))
            return false;
        Take(value, asOfUtc, messageId, nowUtc);
        return true;
    }

    /// <summary>
    /// The other system calls in with it, over what came in the answer to a message of ours: that has our time and not theirs, so which is newer cannot be told by it, and what they call in
    /// with holds.
    /// </summary>
    public void SayOverAnAnswer(string value, DateTime asOfUtc, Guid messageId, DateTime nowUtc) => Take(value, asOfUtc, messageId, nowUtc);

    /// <summary>
    /// Whether <paramref name="text"/> has the form of a number of the other system's: letters, digits and the signs between them, with a digit and no
    /// space. A name, a sentence or anything else that could say something of a person is no number, and is not kept.
    /// </summary>
    public static bool IsNumber(string? text) =>
        text is { Length: > 0 and <= ValueMaxLength } && text.Any(char.IsAsciiDigit)
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '/' or ':' or '#');

    /// <summary>It is never deleted by a person: it goes with its record, or stays.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.reference.never-deleted", "What another system says of a record is never deleted by itself.");

    private void Take(string value, DateTime asOfUtc, Guid messageId, DateTime nowUtc)
    {
        if (Kind == InterfaceReferenceKind.BookingNumber ? !IsNumber(value) : !JailCustodyStatuses.IsKnown(value))
            throw new ArgumentException($"Not a value of an outside reference of the kind {Kind}.", nameof(value));
        if (messageId == Guid.Empty)
            throw new ArgumentException("An outside reference names the message that said it.", nameof(messageId));
        Value = value;
        AsOfUtc = asOfUtc;
        MessageId = messageId;
        ReceivedUtc = nowUtc;
    }
}
