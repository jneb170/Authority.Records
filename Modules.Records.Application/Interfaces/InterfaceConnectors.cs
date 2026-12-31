using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces;

/// <summary>
/// A connector (roadmap 1G.0, D1; <c>Documents/specs/1G.0-interface-engine.md</c>): code shipped in a release that knows
/// one outside product or format, behind this port, with its adapter in <c>Shared.Infrastructure/Interfaces</c>. It
/// declares what it is in <see cref="Descriptor"/>; what it can do comes from the capability interfaces it also implements
/// (<see cref="IInterfaceSender"/> for a connector that sends). A connection is one agency's set-up of one connector.
/// </summary>
/// <remarks>
/// Every connector registered in the host passes the same contract (<c>InterfaceConnectorContract</c> in the integration
/// tests), and a guard test fails one whose descriptor leaves anything out (<see cref="InterfaceConnectorDescriptor.Problems"/>).
/// </remarks>
public interface IInterfaceConnector
{
    InterfaceConnectorDescriptor Descriptor { get; }
}

/// <summary>
/// A connector that sends messages to its system (D1, D27). It never throws for the other system's behaviour: every
/// failure comes back as an outcome that is either "will retry" or "needs a person", with a reason in plain words that
/// carries nothing of the message, the record or a secret. It writes nothing of the content to a log line.
/// </summary>
public interface IInterfaceSender : IInterfaceConnector
{
    /// <summary>
    /// Hands <paramref name="delivery"/> to the other system. The same message (<see cref="InterfaceDelivery.MessageId"/>)
    /// handed over twice changes nothing on the other side, and a record's messages are taken in the order given.
    /// </summary>
    Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A sender whose other side can be asked whether it is there and takes what we sign (PR 13): "check the connection". The question names no
/// record and carries nothing of one, and the other side keeps nothing of it.
/// </summary>
public interface IInterfaceChecker : IInterfaceSender
{
    /// <summary>
    /// <see cref="InterfaceOutcomeKind.Delivered"/> when the other system takes a message signed as ours; any other outcome with its reason, as a send has.
    /// </summary>
    Task<InterfaceDeliveryOutcome> CheckAsync(InterfaceSendContext context, CancellationToken cancellationToken);
}

/// <summary>The product's connectors, as the host registered them.</summary>
public interface IInterfaceConnectorRegistry
{
    /// <summary>Every connector, in catalog order.</summary>
    IReadOnlyList<IInterfaceConnector> All { get; }

    /// <summary>The connector with <paramref name="key"/>, or null.</summary>
    IInterfaceConnector? Find(string? key);
}

/// <summary>
/// What a connector is (D1): its name and kind of system, its direction, the message types it reads or writes, its
/// transport, the most it may ever carry (D19), the kind of destination it is in law (D18) and, for a state's connector,
/// the state (D6). Whether it reaches a real system decides what the host's live-traffic switch holds back (D5); whether
/// it needs an agreement decides what going live needs (D3).
/// </summary>
public sealed record InterfaceConnectorDescriptor
{
    public const int KeyMaxLength = InterfaceConnection.ConnectorKeyMaxLength;

    private static readonly Regex KeyPattern = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);

    /// <summary>Stable key, stored on each connection (<c>loopback</c>, <c>cad-file-import</c>): lower case and hyphens.</summary>
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required InterfaceSystemKind SystemKind { get; init; }
    public required InterfaceDirection Direction { get; init; }
    public required IReadOnlyList<InterfaceMessageType> MessageTypes { get; init; }
    public required InterfaceTransport Transport { get; init; }
    public required InterfaceMaximum Maximum { get; init; }
    public required InterfaceDestinationKind DestinationKind { get; init; }

    /// <summary>The state a state's connector serves (D6), as <see cref="UsStates"/> codes it; null for any state.</summary>
    public string? State { get; init; }

    /// <summary>Whether an agency of <paramref name="state"/> may use it: any state's, or its own state's (D6).</summary>
    public bool OfferedIn(StateProfile state) => State is null || State == state.Code;

    /// <summary>
    /// True when its traffic crosses to or from a system outside this server by machine (D5). False for the loopback
    /// connector, the simulators and a file a signed-in person uploads.
    /// </summary>
    public required bool ReachesRealSystem { get; init; }

    /// <summary>
    /// True when going live needs the information exchange agreement (D3): every connector to another party's system.
    /// False only for a simulator, the loopback connector and the agency's own file import.
    /// </summary>
    public required bool NeedsAgreement { get; init; }

    /// <summary>
    /// True when what it receives goes through a mapping its connection's administrator writes (roadmap 1G.0 PR 4, D2, D37):
    /// a connection to it starts testing only with a mapping live for each message type it receives. False for a state's
    /// format, which is never mapped (D6), and for a connector that reads straight into our message type.
    /// </summary>
    public bool Mapped { get; init; }

    /// <summary>
    /// True when the other side hands its messages in by calling our systems routes with a key (PR 3, D28): one whose transport is
    /// <see cref="InterfaceTransport.HttpsIn"/>, a receiving one that runs inside this server, whose simulator can call in
    /// as a real system would, and one that we call and that calls us back (PR 13b: a jail with a custody status). A connection to any other has no use for a key and is given none.
    /// </summary>
    public bool TakesKeys =>
        Direction is InterfaceDirection.Inbound or InterfaceDirection.Both
        && (Transport is InterfaceTransport.HttpsIn or InterfaceTransport.InProcess
            || (Transport == InterfaceTransport.HttpsOut && Direction == InterfaceDirection.Both));

    /// <summary>
    /// True when the connection is for nothing until the other side calls in. One whose system we call, signed, works without a key: the other side asks for one
    /// when it has something to say (PR 13b).
    /// </summary>
    public bool NeedsKey => TakesKeys && !SignsRequests;

    /// <summary>
    /// It signs what it sends with the secret its connection holds (PR 13, D30): every connector that calls out over HTTPS, and a simulator that
    /// plays the other side of one. A connection to it goes live, and sends, only with a secret stored.
    /// </summary>
    public bool SignsRequests { get; init; }

    /// <summary>
    /// For <see cref="InterfaceDestinationKind.OwnSystem"/>: the system keeps children's records apart, under controls separate from
    /// those of adults' records (PR 12a; Texas: Family Code 58.008(b)(2)). Without it, or without a date of birth that tells it of a child
    /// (<see cref="InterfaceMessageType.BirthDateField"/>), it is sent no child's record.
    /// </summary>
    public bool KeepsChildrensRecordsApart { get; init; }

    /// <summary>
    /// It passes on the mark of an order of nondisclosure (PR 12a), so whoever receives the record knows that it is closed to the
    /// public. Without it, or with a message type that has no field for the mark
    /// (<see cref="InterfaceMessageType.OrderMarkField"/>), another party is sent no record under such an order.
    /// </summary>
    public bool CarriesOrderMark { get; init; }

    /// <summary>What the descriptor leaves out or gets wrong, in plain words; empty for a complete one.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Key) || Key.Length > KeyMaxLength || !KeyPattern.IsMatch(Key))
            problems.Add($"its key must be 1 to {KeyMaxLength} lower-case letters, digits and single hyphens");
        if (string.IsNullOrWhiteSpace(Name))
            problems.Add("it has no name");
        if (string.IsNullOrWhiteSpace(Description))
            problems.Add("it has no description");
        if (SystemKind == InterfaceSystemKind.Unspecified || !Enum.IsDefined(SystemKind))
            problems.Add("it declares no kind of system");
        if (Direction == InterfaceDirection.Unspecified || !Enum.IsDefined(Direction))
            problems.Add("it declares no direction");
        if (Transport == InterfaceTransport.Unspecified || !Enum.IsDefined(Transport))
            problems.Add("it declares no transport");
        if (DestinationKind == InterfaceDestinationKind.Unspecified || !Enum.IsDefined(DestinationKind))
            problems.Add("it declares no kind of destination");
        if (Maximum is null || string.IsNullOrWhiteSpace(Maximum.Description))
            problems.Add("it declares no maximum");
        if (MessageTypes is null || MessageTypes.Count == 0)
            problems.Add("it declares no message type");
        else
        {
            foreach (var type in MessageTypes)
            {
                // Judged by the catalog's entry, not the declared copy, which must be that entry.
                if (InterfaceMessageTypes.Find(type?.Key, type?.Version ?? 0) is not { } known)
                    problems.Add($"its message type {type?.Key} version {type?.Version} is not in the catalog");
                else if (type != known)
                    problems.Add($"its message type {known.Key} version {known.Version} differs from the catalog's");
                else if (!Carries(Direction, known.Direction))
                    problems.Add($"its message type {known.Key} goes {known.Direction.ToString().ToLowerInvariant()}, which it does not");
            }
            if (MessageTypes.GroupBy(t => (t?.Key, t?.Version)).Any(g => g.Count() > 1))
                problems.Add("it declares a message type twice");
        }

        var sends = Direction is InterfaceDirection.Outbound or InterfaceDirection.Both;
        var asks = Direction == InterfaceDirection.Asks;
        if (sends && DestinationKind == InterfaceDestinationKind.ReceivesNothing)
            problems.Add("it sends, so it must declare what its destination is in law");
        if (Direction == InterfaceDirection.Inbound && DestinationKind is not (InterfaceDestinationKind.ReceivesNothing or InterfaceDestinationKind.Unspecified))
            problems.Add("it only receives, so its kind of destination is that it receives nothing");
        if (KeepsChildrensRecordsApart && DestinationKind != InterfaceDestinationKind.OwnSystem)
            problems.Add("only a system of the agency's own declares that it keeps children's records apart");
        if (sends && Maximum is not null)
            problems.AddRange(MaximumProblems());
        if (ReachesRealSystem && !NeedsAgreement)
            problems.Add("it reaches a real system, so going live needs the agreement");
        if (!ReachesRealSystem && Transport == InterfaceTransport.HttpsOut)
            problems.Add("it calls out over HTTPS, so it reaches a real system");
        if (Transport == InterfaceTransport.HttpsOut && !SignsRequests)
            problems.Add("it calls out over HTTPS, so it signs what it sends");
        if (SignsRequests && !sends && !asks)
            problems.Add("it signs what it sends, so it must send");
        if (asks && (SystemKind != InterfaceSystemKind.StateSwitch || DestinationKind != InterfaceDestinationKind.StateSwitch))
            problems.Add("it asks, so its kind of system and of destination is the state's switch");
        if (!asks && DestinationKind == InterfaceDestinationKind.StateSwitch)
            problems.Add("the state's switch is asked and is sent nothing, so it must ask");
        if (asks && Lookups.LookupMessageTypes.All.FirstOrDefault(t => MessageTypes?.Contains(t) != true) is { } leftOut)
            problems.Add($"it asks, so it takes every kind of lookup, and {leftOut.Key} is left out");
        if (!ReachesRealSystem && Transport == InterfaceTransport.HttpsIn)
            problems.Add("it is called over HTTPS from outside, so it reaches a real system");
        if (ReachesRealSystem && Transport == InterfaceTransport.InProcess)
            problems.Add("it runs inside this server, so it reaches no real system");
        if (State is not null && !UsStates.All.Any(s => s.Code == State))
            problems.Add($"its state {State} is not a state code");
        if (Mapped)
        {
            if (Direction is not (InterfaceDirection.Inbound or InterfaceDirection.Both))
                problems.Add("it is mapped, so it receives");
            if (State is not null)
                problems.Add("it serves one state, and a state's format is never mapped");
            foreach (var type in (MessageTypes ?? []).Where(t => t is { Direction: InterfaceDirection.Inbound } && t.Fields.Count == 0))
                problems.Add($"it is mapped, so its message type {type.Key} version {type.Version} must declare its fields");
        }
        // Every type's fields are checked as the registry is built, so a code field with no list never reaches a mapping.
        foreach (var type in (MessageTypes ?? []).Where(t => t is not null))
            problems.AddRange(type.FieldProblems());
        // And the kinds of incoming data a type lets a connection accept by itself (PR 22): each names fields the type has.
        problems.AddRange(Acceptance.InterfaceAcceptanceRegistry.Problems((MessageTypes ?? []).Where(t => t is not null)));
        return problems;
    }

    /// <summary>
    /// What is wrong between the maximum and the message types it sends (D19): it must name each type's kind of record, and only
    /// fields those types have, or the release decision would hold back everything, or say less than the connector carries.
    /// </summary>
    private IEnumerable<string> MaximumProblems()
    {
        var sent = (MessageTypes ?? []).Where(t => t is { Direction: InterfaceDirection.Outbound, RecordKind: not null }).ToList();
        foreach (var type in sent.Where(t => !Maximum.RecordKinds.Contains(t.RecordKind!)))
            yield return $"its message type {type.Key} is about a kind of record ({type.RecordKind}) its maximum does not name";
        foreach (var type in sent)
            if (type.Fields.FirstOrDefault(f => f.Required && !Maximum.Fields.Contains(f.Key)) is { } needed)
                yield return $"its maximum leaves out {needed.Key}, which {type.Key} cannot go without";
        if (Maximum.Fields.FirstOrDefault(f => sent.All(t => t.Field(f) is null)) is { } unknown)
            yield return $"its maximum names a field ({unknown}) that none of its message types has";
    }

    private static bool Carries(InterfaceDirection connector, InterfaceDirection type) =>
        connector == InterfaceDirection.Both || type == connector;
}

/// <summary>
/// The most a connector may ever carry (D19, the second of the three limits): the kinds of record and the fields, in our
/// words. An agency may hold back more, never less; the release table (PR 12a) decides before this does.
/// </summary>
/// <param name="RecordKinds">The kinds of record it can carry (<c>arrest</c>); empty for none.</param>
/// <param name="Fields">The fields it can carry, by our names; empty for none.</param>
/// <param name="Description">What it carries and what it never does, in plain words.</param>
public sealed record InterfaceMaximum(IReadOnlyList<string> RecordKinds, IReadOnlyList<string> Fields, string Description)
{
    /// <summary>A connector that carries no record and no person.</summary>
    public static InterfaceMaximum NoRecords(string description) => new([], [], description);
}

/// <summary>
/// One message type (D1): our own versioned contract for one exchange, in our words. A connector writes it in its own
/// system's format. A new version is a new entry: an older one stays for the connectors that use it.
/// </summary>
/// <param name="Key">Stable key (<c>call-for-service</c>).</param>
/// <param name="Version">The contract's version, from 1.</param>
/// <param name="Direction">Which way it goes: inbound or outbound, never both.</param>
public sealed record InterfaceMessageType(string Key, int Version, InterfaceDirection Direction, string Name, string Description)
{
    /// <summary>
    /// Our fields, in order (PR 4): what a mapping makes. Empty for a type no mapping makes (the loopback's own text, a
    /// state's format).
    /// </summary>
    public IReadOnlyList<InterfaceMessageField> Fields { get; init; } = [];

    /// <summary>
    /// For a type we send: the kind of record it is about (<c>Arrest</c>, as <see cref="RestrictableRecordTypes"/> names it), which the
    /// release decision asks the connector's maximum about (PR 12a, D19). Null for one about no record.
    /// </summary>
    public string? RecordKind { get; init; }

    /// <summary>
    /// For a type we send: it names victims, so the rows of the release table about them are asked (PR 12a). A type that never carries
    /// one says so by leaving this false, and its builder has no field for one.
    /// </summary>
    public bool CarriesVictims { get; init; }

    /// <summary>
    /// For a type we send: the field that says the record is under an order of nondisclosure (PR 12a). Null for a type with none:
    /// whoever received it could not know of the order, so where the release table asks for the order's mark it does not go,
    /// whatever the connector declares.
    /// </summary>
    public string? OrderMarkField { get; init; }

    /// <summary>
    /// For a type we send: the field with the date of birth of the person it is about, which is how whoever receives it tells a child's
    /// record (PR 12a). Without it in the message, or with one that is not a child's, a system that keeps children's records apart
    /// would file a child's with the adults', so it is sent none.
    /// </summary>
    public string? BirthDateField { get; init; }

    /// <summary>For a type we send: it may go before the report is approved, where the destination may have it then (D26).</summary>
    public bool GoesBeforeApproval { get; init; }

    /// <summary>
    /// For a type we send about a record: what can start it, the usual one first (PR 12b, D26). A rule chooses one. Empty for a type no rule
    /// sends.
    /// </summary>
    public IReadOnlyList<InterfaceTrigger> Triggers { get; init; } = [];

    /// <summary>A rule of the agency's says whether and when it is sent (<see cref="Triggers"/>).</summary>
    public bool SentByRule => Direction == InterfaceDirection.Outbound && RecordKind is not null && Triggers.Count > 0;

    /// <summary>
    /// The permission that opens what a message of this type carries, besides <c>interface.content</c> (D32: an inbound call's
    /// content takes <c>call.remarks</c>, PR 5a); null for a type that carries nobody's particulars.
    /// </summary>
    public string? ContentPermission { get; init; }

    /// <summary>
    /// Whether a message of the type can tell of a child before anything says so (a call of a type about a child, D11): its
    /// content then also takes seeing juvenile records.
    /// </summary>
    public bool ContentMayTellOfAChild { get; init; }

    /// <summary>
    /// For a type we receive: what a message of it carries is deleted as soon as it has an outcome, whatever that is, and is never shown to anyone (PR 13b). For one that says
    /// something of a record of ours by its own contract: what it said is on the record then, and an order that removes the record could not find it here. One that is held or failed
    /// is not processed again: the other system sends it again.
    /// </summary>
    public bool ContentGoesWithOutcome { get; init; }

    /// <summary>
    /// For a type we receive: the kinds of acceptance it offers (roadmap 1G.0 PR 22, automatic acceptance, A1), for which a connection can
    /// have a rule. Empty for a type whose messages make no suggestion: what it brings waits for a person, or changes no record.
    /// </summary>
    public IReadOnlyList<Acceptance.InterfaceAcceptanceKind> AcceptanceKinds { get; init; } = [];

    /// <summary>The field with <paramref name="key"/>, or null.</summary>
    public InterfaceMessageField? Field(string? key) => Fields.FirstOrDefault(f => f.Key == key);

    /// <summary>
    /// What is wrong with its fields, in plain words; empty when nothing is. A descriptor's <c>Problems</c> runs it on each of
    /// its types, so a registry with a connector whose type declares a bad field does not build.
    /// </summary>
    public IReadOnlyList<string> FieldProblems()
    {
        var problems = new List<string>();
        foreach (var field in Fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Key) || field.Key.Length > InterfaceMessageField.KeyMaxLength
                || !InterfaceMessageField.KeyPattern.IsMatch(field.Key) || string.IsNullOrWhiteSpace(field.Name))
                problems.Add($"a field of {Key} has no key or name");
            else if (field.Kind == InterfaceFieldKind.Code
                     && (field.CodeList is null || (field.CodeList.Source == InterfaceCodeSource.Fixed) != (field.CodeList.Codes.Count > 0)
                         || field.CodeList.Key.Length > InterfaceCrosswalkEntry.ListKeyMaxLength
                         || field.CodeList.Codes.Any(c => string.IsNullOrWhiteSpace(c.Value) || c.Value.Length > InterfaceCrosswalkEntry.OurValueMaxLength)))
                problems.Add($"the code field {field.Key} of {Key} needs its list of codes");
            else if (field.Kind != InterfaceFieldKind.Code && field.CodeList is not null)
                problems.Add($"the field {field.Key} of {Key} is not a code, so it has no list");
            else if (field.CrosswalkOnly && field.Kind != InterfaceFieldKind.Code)
                problems.Add($"the field {field.Key} of {Key} is not a code, so no crosswalk makes it");
            else if (field.RequiredWith is { } with && (with == field.Key || Field(with) is null))
                problems.Add($"the field {field.Key} of {Key} is required with a field it does not have");
            else if (field.MaxLength < 1)
                problems.Add($"the field {field.Key} of {Key} has no length");
        }
        if (Fields.Where(f => f is not null).GroupBy(f => f.Key).Any(g => g.Count() > 1))
            problems.Add($"{Key} declares a field twice");
        if (OrderMarkField is not null && Field(OrderMarkField) is null)
            problems.Add($"{Key} marks an order of nondisclosure in a field it does not have");
        if (BirthDateField is not null && Field(BirthDateField) is null)
            problems.Add($"{Key} gives the date of birth in a field it does not have");
        return problems;
    }
}

/// <summary>What starts a message (D26): one entry of a message type's list.</summary>
/// <param name="Key">Stable key, kept on each rule.</param>
/// <param name="Name">In plain words, to follow "When".</param>
public sealed record InterfaceTrigger(string Key, string Name);

/// <summary>What kind of value one of our fields holds, which decides the changes that can make it (PR 4, D37).</summary>
public enum InterfaceFieldKind
{
    /// <summary>Text, at most the field's length.</summary>
    Text,

    /// <summary>An instant, kept in UTC: made by the date and time change only.</summary>
    Instant,

    /// <summary>A whole number in the field's unit, within its range.</summary>
    WholeNumber,

    /// <summary>One of our codes from the field's list: made by a crosswalk, or given as one of ours.</summary>
    Code,
}

/// <summary>One code of ours in a code list.</summary>
public sealed record InterfaceCode(string Value, string Label);

/// <summary>Where a code list's codes come from.</summary>
public enum InterfaceCodeSource
{
    /// <summary>Ours, declared with the message type (PR 4).</summary>
    Fixed = 0,

    /// <summary>The agency's users: an officer a dispatch system names (PR 5a). A code is the user's id.</summary>
    AgencyUsers,

    /// <summary>The agency's units (PR 5a). A code is the unit's id.</summary>
    AgencyUnits,
}

/// <summary>
/// One of our code lists a field takes its value from (PR 4). <see cref="Key"/> names the connection's crosswalk for it. A fixed
/// list declares its codes with the message type; an agency's own (its users, its units, PR 5a) declares only where they come
/// from, and is filled for one agency when an answer is saved, a crosswalk is shown or a message is mapped
/// (<c>InterfaceAgencyCodes</c>). A list read from a picklist or the charge catalog comes with the message type that first
/// needs one.
/// </summary>
public sealed record InterfaceCodeList(string Key, string Name, IReadOnlyList<InterfaceCode> Codes)
{
    public InterfaceCodeSource Source { get; init; }

    /// <summary>Our code equal to <paramref name="value"/> (trimmed, any case), as we write it; or null.</summary>
    public string? Ours(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Codes.FirstOrDefault(c => string.Equals(c.Value, trimmed, StringComparison.OrdinalIgnoreCase))?.Value;
    }
}

/// <summary>
/// One of our fields in a message type (PR 4): its key (lower case and hyphens), its name in plain words, its kind, whether
/// a message needs it, its limits, and, for a code, its list. <see cref="Aliases"/> are other names a source may give it, for
/// "suggest matches" only.
/// </summary>
public sealed record InterfaceMessageField(
    string Key,
    string Name,
    InterfaceFieldKind Kind,
    bool Required = false,
    int MaxLength = 200,
    InterfaceCodeList? CodeList = null,
    int? Minimum = null,
    int? Maximum = null)
{
    public const int KeyMaxLength = 64;

    internal static readonly Regex KeyPattern = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);

    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>
    /// Made by a crosswalk and nothing else (PR 5a): never copied, never a constant. For a code whose answer decides who may see
    /// the record (a call type about a child, D11), so every value of theirs is answered by a person and no mapping line
    /// answers for them all.
    /// </summary>
    public bool CrosswalkOnly { get; init; }

    /// <summary>
    /// For a type we send: the list the field is in, once for each of its items (an arrest's charges), or null for a field the
    /// message has once (PR 12a).
    /// </summary>
    public string? List { get; init; }

    /// <summary>The key of a field that needs this one: when that one came out with a value and this one empty, the message is held (PR 5a).</summary>
    public string? RequiredWith { get; init; }
}

/// <summary>
/// The message types the product has (D1). PR 1 has the loopback's test message out, PR 2 its test message in, PR 4 the
/// mapping test bench's test item, PR 5a <c>call-for-service</c>, PR 12a <c>arrest-for-booking</c>, and PR 13b what follows it: <c>arrest-cancelled</c>
/// and <c>custody-status</c>.
/// </summary>
public static class InterfaceMessageTypes
{
    /// <summary>A test message the loopback connector carries: free text of the test's own, never a record or a person.</summary>
    public static readonly InterfaceMessageType LoopbackTest = new(
        "loopback-test", 1, InterfaceDirection.Outbound, "Loopback test message",
        "A test message the loopback connector carries inside this server. It holds no record and no person.");

    /// <summary>
    /// A test message the loopback connector receives (PR 2): text of the test's own, read as one item of one field. It
    /// becomes no call and no suggestion.
    /// </summary>
    public static readonly InterfaceMessageType LoopbackTestIn = new(
        "loopback-test-in", 1, InterfaceDirection.Inbound, "Loopback test message in",
        "A test message received by the loopback connector inside this server. It holds no record and no person.");

    /// <summary>The kinds of test item (<see cref="TestItemIn"/>): a fixed list of ours, so its crosswalk has something to map to.</summary>
    public static readonly InterfaceCodeList TestItemKinds = new("test-item-kind", "Kind of test item",
    [
        new("routine", "Routine"),
        new("urgent", "Urgent"),
        new("report-needed", "Report needed"),
    ]);

    /// <summary>
    /// A made-up item the mapping test bench reads from a file (PR 4): one field of each kind a mapping makes, so a mapping and
    /// its crosswalk can be tried end to end. It holds no record and no person, and nothing applies it.
    /// </summary>
    public static readonly InterfaceMessageType TestItemIn = new(
        "test-item", 1, InterfaceDirection.Inbound, "Test item",
        "A made-up item read from a test file to try a mapping and its crosswalk. It holds no record and no person.")
    {
        Fields =
        [
            new("reference", "Reference", InterfaceFieldKind.Text, Required: true, MaxLength: 40)
                { Aliases = ["ref", "id", "number", "item number"] },
            new("occurred", "Occurred", InterfaceFieldKind.Instant) { Aliases = ["time", "date", "when", "occurred at", "date time"] },
            new("kind", "Kind", InterfaceFieldKind.Code, MaxLength: 40, CodeList: TestItemKinds) { Aliases = ["type", "category", "code"] },
            new("length", "Length (inches)", InterfaceFieldKind.WholeNumber, Minimum: 0, Maximum: 1200) { Aliases = ["size", "height"] },
            new("title", "Title", InterfaceFieldKind.Text, MaxLength: 200) { Aliases = ["name", "summary", "description"] },
            new("note", "Note", InterfaceFieldKind.Text, MaxLength: 500) { Aliases = ["notes", "comment", "comments"] },
        ],
    };

    /// <summary>One call from a dispatch system (PR 5a, D10): <see cref="Calls.CallForServiceMessage"/> has its fields.</summary>
    public static readonly InterfaceMessageType CallForService = Calls.CallForServiceMessage.Type;

    /// <summary>One arrest, for the jail the person is taken to (PR 12a, D19, D26): <see cref="Release.ArrestForBookingMessage"/> has its fields.</summary>
    public static readonly InterfaceMessageType ArrestForBooking = Release.ArrestForBookingMessage.Type;

    /// <summary>That an arrest the jail was sent is void (PR 13b, D23, D26): <see cref="Release.ArrestCancelledMessage"/> has its fields.</summary>
    public static readonly InterfaceMessageType ArrestCancelled = Release.ArrestCancelledMessage.Type;

    /// <summary>What a jail says of an arrest it was sent (PR 13b, D24): <see cref="References.CustodyStatusMessage"/> has its fields.</summary>
    public static readonly InterfaceMessageType CustodyStatus = References.CustodyStatusMessage.Type;

    public static readonly IReadOnlyList<InterfaceMessageType> All =
        [LoopbackTest, LoopbackTestIn, TestItemIn, CallForService, ArrestForBooking, ArrestCancelled, CustodyStatus, .. Lookups.LookupMessageTypes.All];

    /// <summary>The message type with <paramref name="key"/> and <paramref name="version"/>, or null.</summary>
    public static InterfaceMessageType? Find(string? key, int version) =>
        All.FirstOrDefault(t => t.Key == key && t.Version == version);
}

/// <summary>
/// One message handed to a connector to send (D21, D22). The engine builds it from the record at send time; the
/// connector writes it in its system's format.
/// </summary>
/// <param name="MessageId">Ours: the same message handed over again carries the same id, and the other side keeps it once.</param>
/// <param name="RecordKey">The record the message is about (its kind and id), for the order of its messages; empty for none.</param>
/// <param name="Sequence">The message's place among the record's messages on the connection, from 1: rises (PR 12b).</param>
/// <param name="Content">What is sent, in our message type's form. Never logged.</param>
public sealed record InterfaceDelivery(
    Guid MessageId, InterfaceMessageType MessageType, string RecordKey, long Sequence, ReadOnlyMemory<byte> Content);

/// <summary>What the engine tells a connector about the connection it sends for.</summary>
/// <param name="Timeout">How long the other system has to answer before the send counts as not answered.</param>
public sealed record InterfaceSendContext(Guid ConnectionId, Guid AgencyId, TimeSpan Timeout)
{
    /// <summary>Where to call (PR 13): the address the platform operator approved for the connection. Set for a connector over <see cref="InterfaceTransport.HttpsOut"/>.</summary>
    public Sending.InterfaceApprovedAddress? Address { get; init; }

    /// <summary>What to sign with (PR 13). Set for a connector that <see cref="InterfaceConnectorDescriptor.SignsRequests"/>.</summary>
    public Sending.InterfaceSecretText? Secret { get; init; }
}

/// <summary>What became of a send (D27).</summary>
public enum InterfaceOutcomeKind
{
    /// <summary>The other system has it (now or already).</summary>
    Delivered,

    /// <summary>A temporary failure or a refusal of us, not of the record: sent again later.</summary>
    WillRetry,

    /// <summary>The other system refused the record itself: not sent again until a person acts.</summary>
    NeedsPerson,
}

/// <summary>
/// The outcome of one send (D27). <see cref="Reason"/> is plain words for the monitor and carries nothing of the content,
/// the record or a secret.
/// </summary>
/// <param name="OtherSystemReference">What the other system calls the message, when it says.</param>
/// <param name="AlreadyHad">The other system already had this message, or keeps a later one about the record: nothing changed there.</param>
public sealed record InterfaceDeliveryOutcome(
    InterfaceOutcomeKind Kind, InterfaceFailureCause Cause, string? Reason, string? OtherSystemReference, bool AlreadyHad)
{
    /// <summary>The number the other system has the person of the record under (PR 13b, D24), when its answer gives one: not what it calls the message.</summary>
    public string? BookingNumber { get; init; }

    /// <summary>How long the other system asked us to wait (its <c>Retry-After</c>; PR 13), when it said. The engine waits at least that, up to an hour.</summary>
    public TimeSpan? RetryAfter { get; init; }

    public static InterfaceDeliveryOutcome Delivered(string? otherSystemReference, bool alreadyHad = false) =>
        new(InterfaceOutcomeKind.Delivered, InterfaceFailureCause.None, null, otherSystemReference, alreadyHad);

    /// <summary>A temporary failure or a refusal of us: <paramref name="cause"/> is any but <see cref="InterfaceFailureCause.RecordRefused"/>.</summary>
    public static InterfaceDeliveryOutcome Retry(InterfaceFailureCause cause, string reason)
    {
        if (cause is InterfaceFailureCause.None or InterfaceFailureCause.RecordRefused)
            throw new ArgumentException("A send that will be retried failed for a temporary cause or a refusal of us.", nameof(cause));
        return new(InterfaceOutcomeKind.WillRetry, cause, Required(reason), null, false);
    }

    /// <summary>The other system refused the record: a person must act.</summary>
    public static InterfaceDeliveryOutcome Person(string reason) =>
        new(InterfaceOutcomeKind.NeedsPerson, InterfaceFailureCause.RecordRefused, Required(reason), null, false);

    private static string Required(string reason) =>
        string.IsNullOrWhiteSpace(reason) ? throw new ArgumentException("A failure carries its reason in plain words.", nameof(reason)) : reason;
}
