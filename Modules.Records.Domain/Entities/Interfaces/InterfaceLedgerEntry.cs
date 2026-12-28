using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Why a record was not sent (roadmap 1G.0 PR 12a, D18): kept on the ledger by name, so a value is never renamed; a new one goes at
/// the end. Its order is the order the reasons are told in.
/// </summary>
public enum InterfaceWithheldReason
{
    /// <summary>A court order is taking it away, or did before a backup was restored.</summary>
    HeldForCourtOrder = 0,
    SealedByOrder,
    Deleted,
    AboutAChild,

    /// <summary>No date of birth is recorded for the person, so nobody can say that they are not a child.</summary>
    AgeNotKnown,
    NamesAnotherChild,

    /// <summary>The agency marked it Sensitive or Internal.</summary>
    RestrictedByAgency,
    UnderNondisclosure,
    ProtectedVictim,
    ChildVictim,
    NotApproved,

    /// <summary>The connector does not carry records of this kind, or not with a field the message cannot go without.</summary>
    NotCarried,
}

/// <summary>What a ledger entry says happened. Stored by name; a new one goes at the end.</summary>
public enum InterfaceLedgerOutcome
{
    /// <summary>It left the agency, and the other system said that it has it.</summary>
    Sent = 0,

    /// <summary>It was due and held back.</summary>
    Withheld,

    /// <summary>It was handed over, and the other system has not said that it has it: it may have left (PR 12b).</summary>
    NotConfirmed,

    /// <summary>It was handed over, and the other system refused it: it was seen there, and not taken (PR 12b).</summary>
    Refused,
}

/// <summary>To whom, as it stood then: a later change to the connection or its agreement does not rewrite what the ledger says.</summary>
/// <param name="Party">The other party as the agreement names it, or the connection's name where no agreement is needed.</param>
/// <param name="Ori">The other party's ORI (CJIS CA-3 d), where the agreement holds one.</param>
public sealed record InterfaceLedgerDestination(string Party, string? Ori, InterfaceDestinationKind Kind);

/// <summary>
/// One line of "what left the agency, and what was held back" (roadmap 1G.0, D33, D38): the connection and to whom, the message
/// type, the record, the decision and the table that made it, and for a message that went, which people and which fields by name.
/// Never what a field said. It outlives the message's content.
/// </summary>
/// <remarks>
/// It holds the record's id and not its number: a number is shown, where it is, only by a reader who may see the record, and the
/// row of a sealed record therefore carries none. A withheld entry names no person. A line about a message is added before the message is
/// handed over, so nothing leaves that the ledger does not tell of, and the other system's answer is written on it
/// (<see cref="Answered"/>); nothing else of a line ever changes. An order that removes the record deletes them, after the list of copies
/// that left was made from them (3.3, D30).
/// </remarks>
public sealed class InterfaceLedgerEntry : IMultiTenant, IAgencyOwned
{
    public const int PartyMaxLength = InterfaceConnection.OtherPartyMaxLength;
    public const int OriMaxLength = 20;
    public const int RecordTypeMaxLength = 40;
    public const int FieldsMaxLength = 2000;
    public const int ReasonsMaxLength = 300;

    private const char Separator = ',';

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string Party { get; private set; } = string.Empty;
    public string? PartyOri { get; private set; }
    public InterfaceDestinationKind DestinationKind { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;
    public int MessageTypeVersion { get; private set; }

    /// <summary>The message that carried it; null for one that was withheld.</summary>
    public Guid? MessageId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>The record's version the decision was made on (<c>AggregateRoot.Version</c>).</summary>
    public long RecordVersion { get; private set; }

    public InterfaceLedgerOutcome Outcome { get; private set; }

    /// <summary>The release table that decided ("TX-1"); null in a state with none.</summary>
    public string? ReleaseTable { get; private set; }

    /// <summary>Why it was withheld, each <see cref="InterfaceWithheldReason"/> by name, in their order.</summary>
    public string? ReasonNames { get; private set; }

    /// <summary>What was changed before it left, each <see cref="InterfaceReleaseSubject"/> by name.</summary>
    public string? ChangeNames { get; private set; }

    /// <summary>The fields that went, by our keys.</summary>
    public string? FieldKeys { get; private set; }

    public DateTime AtUtc { get; private set; }

    /// <summary>
    /// For a record held back: something about it went to this connection before (D23). Whoever keeps the other system in step has to tell
    /// them; for a court order that is a person's act, and never a message of ours.
    /// </summary>
    public bool SentBefore { get; private set; }

    /// <summary>
    /// The last line that a reader who carries no court order out is shown says the same as this one: only a line held for an order, or of a
    /// sealed record that something left of before, came between, and two equal lines in a row would tell them so. This one is not shown to them
    /// either (PR 12b).
    /// </summary>
    public bool RepeatsWithoutHeld { get; private set; }

    /// <summary>As <see cref="RepeatsWithoutHeld"/>, for a reader who may not read the register: they are shown no line about an order at all.</summary>
    public bool RepeatsWithoutOrders { get; private set; }

    private readonly List<InterfaceLedgerPerson> _people = [];

    /// <summary>The people of the name index in it, where it went.</summary>
    public IReadOnlyList<InterfaceLedgerPerson> People => _people.AsReadOnly();

    public IReadOnlyList<InterfaceWithheldReason> Reasons => Split(ReasonNames).Select(Enum.Parse<InterfaceWithheldReason>).ToList();
    public IReadOnlyList<InterfaceReleaseSubject> Changes => Split(ChangeNames).Select(Enum.Parse<InterfaceReleaseSubject>).ToList();
    public IReadOnlyList<string> Fields => Split(FieldKeys).ToList();

    private InterfaceLedgerEntry() { } // EF Core materialization.

    /// <summary>A record that was due and was held back.</summary>
    public static InterfaceLedgerEntry Withheld(
        InterfaceConnection connection, InterfaceLedgerDestination destination, string messageTypeKey, int messageTypeVersion,
        string recordType, Guid recordId, long recordVersion, string? releaseTable, IReadOnlyCollection<InterfaceWithheldReason> reasons,
        DateTime nowUtc, bool sentBefore = false)
    {
        if (reasons.Count == 0)
            throw new ArgumentException("A withheld record has a reason.", nameof(reasons));
        var entry = Of(connection, destination, messageTypeKey, messageTypeVersion, recordType, recordId, recordVersion, releaseTable, nowUtc);
        entry.Outcome = InterfaceLedgerOutcome.Withheld;
        entry.ReasonNames = Join(reasons.Distinct().Order().Select(r => r.ToString()), ReasonsMaxLength);
        entry.SentBefore = sentBefore;
        return entry;
    }

    /// <summary>
    /// A record that is about to be handed over (PR 12b): written in a save of its own before it is, and <see cref="InterfaceLedgerOutcome.NotConfirmed"/>
    /// until the other system answers.
    /// </summary>
    public static InterfaceLedgerEntry HandedOver(
        InterfaceConnection connection, InterfaceLedgerDestination destination, string messageTypeKey, int messageTypeVersion, Guid messageId,
        string recordType, Guid recordId, long recordVersion, string? releaseTable, IReadOnlyCollection<InterfaceReleaseSubject> changes,
        IReadOnlyCollection<string> fields, IReadOnlyCollection<Guid> peopleNameIds, DateTime nowUtc)
    {
        if (messageId == Guid.Empty)
            throw new ArgumentException("What left names the message that carried it.", nameof(messageId));
        if (fields.Count == 0)
            throw new ArgumentException("What left says which fields went.", nameof(fields));
        var entry = Of(connection, destination, messageTypeKey, messageTypeVersion, recordType, recordId, recordVersion, releaseTable, nowUtc);
        entry.Outcome = InterfaceLedgerOutcome.NotConfirmed;
        entry.MessageId = messageId;
        entry.ChangeNames = changes.Count == 0 ? null : Join(changes.Distinct().Order().Select(c => c.ToString()), ReasonsMaxLength);
        entry.FieldKeys = Join(fields, FieldsMaxLength);
        entry._people.AddRange(peopleNameIds.Where(n => n != Guid.Empty).Distinct().Select(n => new InterfaceLedgerPerson(entry.Id, n)));
        return entry;
    }

    /// <summary>
    /// What the other system said of it. That it has it is the last word: a refusal that comes later, of the same message handed over again, does
    /// not undo it.
    /// </summary>
    public void Answered(InterfaceLedgerOutcome answer)
    {
        if (answer is not (InterfaceLedgerOutcome.Sent or InterfaceLedgerOutcome.Refused))
            throw new ArgumentException("The other system has it or refused it.", nameof(answer));
        if (Outcome == InterfaceLedgerOutcome.Withheld)
            throw new InvalidOperationException($"Ledger line {Id} is of a record held back: nothing was handed over to answer.");
        if (Outcome != InterfaceLedgerOutcome.Sent)
            Outcome = answer;
    }

    /// <summary>Marks a line that repeats, for some readers, the last one they were shown.</summary>
    public void Repeats(bool withoutHeld, bool withoutOrders)
    {
        RepeatsWithoutHeld = withoutHeld;
        RepeatsWithoutOrders = withoutOrders;
    }

    /// <summary>Whether <paramref name="later"/> only says again what this entry says: the same decision, for the same reasons, by the same table.</summary>
    public bool SaysTheSameAs(InterfaceLedgerEntry later) =>
        Outcome == InterfaceLedgerOutcome.Withheld && later.Outcome == InterfaceLedgerOutcome.Withheld
        && ConnectionId == later.ConnectionId && MessageTypeKey == later.MessageTypeKey && MessageTypeVersion == later.MessageTypeVersion
        && RecordType == later.RecordType && RecordId == later.RecordId
        && ReleaseTable == later.ReleaseTable && ReasonNames == later.ReasonNames && SentBefore == later.SentBefore
        && Party == later.Party && PartyOri == later.PartyOri && DestinationKind == later.DestinationKind;

    private static InterfaceLedgerEntry Of(
        InterfaceConnection connection, InterfaceLedgerDestination destination, string messageTypeKey, int messageTypeVersion,
        string recordType, Guid recordId, long recordVersion, string? releaseTable, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination.Party);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageTypeKey);
        if (!RestrictableRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown record type: {recordType}.", nameof(recordType));
        if (recordId == Guid.Empty)
            throw new ArgumentException("An entry is about a record.", nameof(recordId));
        return new InterfaceLedgerEntry
        {
            Id = Guid.NewGuid(),
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            ConnectionId = connection.Id,
            Party = destination.Party,
            PartyOri = destination.Ori,
            DestinationKind = destination.Kind,
            MessageTypeKey = messageTypeKey,
            MessageTypeVersion = messageTypeVersion,
            RecordType = recordType,
            RecordId = recordId,
            RecordVersion = recordVersion,
            ReleaseTable = releaseTable,
            AtUtc = nowUtc,
        };
    }

    private static string Join(IEnumerable<string> names, int maxLength)
    {
        var joined = string.Join(Separator, names);
        return joined.Length <= maxLength
            ? joined
            : throw new InvalidOperationException("The ledger's column is too short for what it must say; widen it.");
    }

    private static string[] Split(string? names) => names?.Split(Separator, StringSplitOptions.RemoveEmptyEntries) ?? [];
}

/// <summary>
/// A person of the name index a message that left told of (D32), so an order about that person finds it. With an id of its own: an order
/// that says an arrest named the wrong person takes that person off the line, and the line stays (3.3, D17).
/// </summary>
public sealed class InterfaceLedgerPerson
{
    public Guid Id { get; private set; }
    public Guid EntryId { get; private set; }
    public Guid NameId { get; private set; }

    private InterfaceLedgerPerson() { } // EF Core materialization.

    internal InterfaceLedgerPerson(Guid entryId, Guid nameId)
    {
        Id = Guid.NewGuid();
        EntryId = entryId;
        NameId = nameId;
    }
}
