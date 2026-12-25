namespace Modules.Records.Domain.DomainEvents;

// Hazard notes on a place (roadmap 1.12, D17, D23). They are the writing agency's. What a note said is kept with each change of it, since the
// note itself holds only the latest: the audit log withholds every one of these rows from a reader who may not see each protected victim's name,
// as it does a location's changes (AuditLogNameRows). None names the report a note was learned from.

public sealed record PremiseNoteWrittenDomainEvent(
    Guid NoteId,
    Guid LocationId,
    string CategoryCode,
    string SourceType,
    DateOnly ReviewOn,
    Guid UserId,
    string? Remarks) : DomainEvent;

/// <summary>The note says something else than before, which reviews it too.</summary>
public sealed record PremiseNoteChangedDomainEvent(
    Guid NoteId,
    Guid LocationId,
    string CategoryCode,
    DateOnly ReviewOn,
    Guid UserId,
    string? Remarks) : DomainEvent;

/// <summary>Somebody looked at the note and left it as it is.</summary>
public sealed record PremiseNoteReviewedDomainEvent(
    Guid NoteId,
    Guid LocationId,
    string CategoryCode,
    DateOnly ReviewOn,
    Guid UserId) : DomainEvent;

public sealed record PremiseNoteRemovedDomainEvent(
    Guid NoteId,
    Guid LocationId,
    string CategoryCode,
    Guid UserId,
    string RemovedReason) : DomainEvent;
