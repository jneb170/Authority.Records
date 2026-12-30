using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.DomainEvents;

// The interface engine's connections (roadmap 1G.0, D2; CJIS AC-2(4), CA-3). Each change is an event, which AppDbContext
// writes as the change's audit row: the message names the connection, never a record, since a connection holds none. The
// name is typed text, so it is ConnectionName, which the audit row scrubs as it scrubs a reason. None has a handler but the
// change that stops or starts automatic acceptance, which the home page's notifications hear (WorkNoticeHandler, PR 23).

/// <summary>A connection was made, in set-up.</summary>
public sealed record InterfaceConnectionCreatedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectorKey, string ConnectionName) : DomainEvent;

/// <summary>What a connection is changed: its name or its agreement. <paramref name="What"/> names the parts, never their values.</summary>
/// <param name="Acceptance">
/// Set when the change stopped the connection's automatic acceptance or started it again (PR 23, A16 to A18): whoever may start it is
/// told of a stop on their home page. The same event, so a stop stays one audit row, and the release before reads it as any change.
/// </param>
/// <param name="AcceptanceStoppedFor">
/// Whose request the stop followed (a new matching put live), who is not told of it; null when the engine found a limit reached.
/// Not the row's actor: the stop is the system's.
/// </param>
public sealed record InterfaceConnectionChangedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, string What,
    InterfaceAcceptanceTurn? Acceptance = null, Guid? AcceptanceStoppedFor = null) : DomainEvent;

/// <summary>A connection moved from one status to another: to test, live, paused or retired.</summary>
public sealed record InterfaceConnectionStatusChangedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, InterfaceConnectionStatus From, InterfaceConnectionStatus To) : DomainEvent;

/// <summary>A person had a connection's messages of one cause processed again (PR 9): the cause and how many, never what they carry.</summary>
public sealed record InterfaceMessagesSentBackDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, bool TestMode, InterfaceMessageOutcome Outcome, InterfaceHeldCause HeldCause,
    int Messages) : DomainEvent;

/// <summary>
/// A batch past the connection's number was let through to automatic acceptance (PR 23, A28): by a person who confirmed its count, or with nobody asked
/// because the connection takes files of any size. How many records, and what was confirmed, never which.
/// </summary>
/// <param name="FileRuleRevision">The version of the connection's choice for files that let it through: who set it is in the connection's history.</param>
public sealed record InterfaceBatchLetThroughDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, Guid BatchId, string Origin, string LetThrough, int Size, int? Reports, int? Corrections,
    int FileRuleRevision) : DomainEvent;

/// <summary>
/// A person had many of a connection's records sent again (PR 12b): which, in words without a record (<paramref name="What"/>), and how many; null for a period,
/// where the number beside what then left would tell the audit log's readers of one that a court order holds back.
/// </summary>
public sealed record InterfaceRecordsSentAgainDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, string What, int? Records) : DomainEvent;

/// <summary>
/// A key was made for a system to call in with (PR 3, D28; CJIS IA-5, AC-2(4)): by its identifier, never the key or its hash.
/// <paramref name="NetworkRanges"/> is how many ranges it is held to, 0 for none.
/// </summary>
public sealed record InterfaceKeyMadeDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, Guid KeyId, string KeyIdentifier, InterfaceKeyMode Mode, DateTime ExpiresUtc,
    int NetworkRanges, string? Replaces) : DomainEvent;

/// <summary>A key was revoked, replaced (it may work until <paramref name="StopsUtc"/>) or disabled because it was not used (PR 3, D28, D29).</summary>
public sealed record InterfaceKeyStoppedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, Guid KeyId, string KeyIdentifier, InterfaceKeyMode Mode, InterfaceKeyStop Why,
    DateTime StopsUtc, int WorksForHours) : DomainEvent;

/// <summary>
/// A person had the other system asked whether it answers and takes our signature (PR 13; CJIS AU-3): a call out of this server that names no record.
/// <paramref name="Cause"/> is what was wrong where it did not, by our kinds: never its words. Not answered with no cause is a check that ended before that was known: the
/// person left, or an error on our side.
/// </summary>
public sealed record InterfaceConnectionCheckedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, bool Answered, InterfaceFailureCause Cause) : DomainEvent;

/// <summary>
/// The secret a connection's messages are signed with was stored, or another put in its place (PR 13, D30; CJIS IA-5): that it was, and how long it
/// lasts, never anything of it.
/// </summary>
public sealed record InterfaceSigningSecretStoredDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, bool Replaces, DateTime EndsUtc) : DomainEvent;
