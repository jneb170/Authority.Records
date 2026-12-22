using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.DomainEvents;

// The interface engine's connections (roadmap 1G.0, D2; CJIS AC-2(4), CA-3). Each change is an event, which AppDbContext
// writes as the change's audit row: the message names the connection, never a record, since a connection holds none. The
// name is typed text, so it is ConnectionName, which the audit row scrubs as it scrubs a reason. None has a handler.

/// <summary>A connection was made, in set-up.</summary>
public sealed record InterfaceConnectionCreatedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectorKey, string ConnectionName) : DomainEvent;

/// <summary>What a connection is changed: its name or its agreement. <paramref name="What"/> names the parts, never their values.</summary>
public sealed record InterfaceConnectionChangedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, string What) : DomainEvent;

/// <summary>A connection moved from one status to another: to test, live, paused or retired.</summary>
public sealed record InterfaceConnectionStatusChangedDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, InterfaceConnectionStatus From, InterfaceConnectionStatus To) : DomainEvent;

/// <summary>A person had a connection's messages of one cause processed again (PR 9): the cause and how many, never what they carry.</summary>
public sealed record InterfaceMessagesSentBackDomainEvent(
    Guid ConnectionId, Guid AgencyId, string ConnectionName, bool TestMode, InterfaceMessageOutcome Outcome, InterfaceHeldCause HeldCause,
    int Messages) : DomainEvent;
