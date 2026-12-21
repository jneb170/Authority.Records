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
        if (sends && DestinationKind == InterfaceDestinationKind.ReceivesNothing)
            problems.Add("it sends, so it must declare what its destination is in law");
        if (Direction == InterfaceDirection.Inbound && DestinationKind is not (InterfaceDestinationKind.ReceivesNothing or InterfaceDestinationKind.Unspecified))
            problems.Add("it only receives, so its kind of destination is that it receives nothing");
        if (ReachesRealSystem && !NeedsAgreement)
            problems.Add("it reaches a real system, so going live needs the agreement");
        if (!ReachesRealSystem && Transport == InterfaceTransport.HttpsOut)
            problems.Add("it calls out over HTTPS, so it reaches a real system");
        if (ReachesRealSystem && Transport == InterfaceTransport.InProcess)
            problems.Add("it runs inside this server, so it reaches no real system");
        if (State is not null && !UsStates.All.Any(s => s.Code == State))
            problems.Add($"its state {State} is not a state code");
        return problems;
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
public sealed record InterfaceMessageType(string Key, int Version, InterfaceDirection Direction, string Name, string Description);

/// <summary>
/// The message types the product has (D1). PR 1 has the loopback's test message out, PR 2 its test message in;
/// <c>call-for-service</c> comes with PR 5a and <c>arrest-for-booking</c> with PR 12a.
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

    public static readonly IReadOnlyList<InterfaceMessageType> All = [LoopbackTest, LoopbackTestIn];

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
/// <param name="Sequence">The record's version the message was built from (<c>AggregateRoot.Version</c>): rises.</param>
/// <param name="Content">What is sent, in our message type's form. Never logged.</param>
public sealed record InterfaceDelivery(
    Guid MessageId, InterfaceMessageType MessageType, string RecordKey, long Sequence, ReadOnlyMemory<byte> Content);

/// <summary>What the engine tells a connector about the connection it sends for.</summary>
/// <param name="Timeout">How long the other system has to answer before the send counts as not answered.</param>
public sealed record InterfaceSendContext(Guid ConnectionId, Guid AgencyId, TimeSpan Timeout);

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

/// <summary>Why a send did not deliver (D27), so the monitor can group failures by cause.</summary>
public enum InterfaceFailureCause
{
    None = 0,

    /// <summary>No answer at all.</summary>
    NoAnswer,

    /// <summary>An answer, too late.</summary>
    TimedOut,

    /// <summary>The other system failed (a 5xx).</summary>
    ServerError,

    /// <summary>The other system refused our credential (401, 403): the connection's problem, not the record's.</summary>
    CredentialRefused,

    /// <summary>The other system asked us to slow down (429): the connection's problem.</summary>
    SlowDown,

    /// <summary>The other system refused the record (another 4xx, a validation error): needs a person.</summary>
    RecordRefused,
}

/// <summary>
/// The outcome of one send (D27). <see cref="Reason"/> is plain words for the monitor and carries nothing of the content,
/// the record or a secret.
/// </summary>
/// <param name="OtherSystemReference">What the other system calls the message, when it says.</param>
/// <param name="AlreadyHad">The other system already had this message: nothing changed there.</param>
public sealed record InterfaceDeliveryOutcome(
    InterfaceOutcomeKind Kind, InterfaceFailureCause Cause, string? Reason, string? OtherSystemReference, bool AlreadyHad)
{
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
