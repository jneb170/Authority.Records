using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.DomainEvents;

// Case events carry ids and codes only. Reasons are free text that can hold victim or suspect
// detail, so they stay in the case's history tables and out of the outbox and audit payloads.

/// <summary>A case was opened on an incident. Always Unassigned at this point.</summary>
public sealed record CaseOpenedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>A primary investigator was assigned, or the case was reassigned to someone else or another unit.</summary>
public sealed record CaseAssignedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid? PreviousInvestigatorUserId,
    Guid InvestigatorUserId,
    Guid? UnitId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The primary investigator was removed and the case returned to the unassigned queue.</summary>
public sealed record CaseUnassignedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    Guid PreviousInvestigatorUserId,
    Guid ChangedByUserId)
    : DomainEvent;

/// <summary>The case moved between statuses, including suspension, closure and reopening.</summary>
public sealed record CaseStatusChangedDomainEvent(
    Guid CaseId,
    Guid IncidentId,
    CaseStatus PreviousStatus,
    CaseStatus NewStatus,
    string? Disposition,
    Guid ChangedByUserId)
    : DomainEvent;
