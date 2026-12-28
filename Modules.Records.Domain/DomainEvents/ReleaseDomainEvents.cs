namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A public information request was logged (roadmap 1.19). Carries the dates, never the requester's details or what
/// was asked for (personal information, decision D3).
/// </summary>
public sealed record ReleaseRequestLoggedDomainEvent(
    Guid RequestId, int Year, long Number, DateOnly ReceivedOn, DateOnly? StatutoryDueOn, DateOnly? DueOn) : DomainEvent;

/// <summary>A request's details, status, steps or assignment changed. <paramref name="What"/> is in words and never holds requester details.</summary>
public sealed record ReleaseRequestChangedDomainEvent(Guid RequestId, int Year, long Number, string What) : DomainEvent;

/// <summary>A victim pseudonym was recorded (CCP ch. 58). Names the involvement and incident, never the victim's true name.</summary>
public sealed record VictimPseudonymRecordedDomainEvent(
    Guid PseudonymId, Guid InvolvementId, string OwnerType, Guid OwnerId, string Basis, DateOnly FormReceivedOn) : DomainEvent;

/// <summary>A victim pseudonym recorded in error was withdrawn.</summary>
public sealed record VictimPseudonymWithdrawnDomainEvent(Guid PseudonymId, Guid InvolvementId, string OwnerType, Guid OwnerId) : DomainEvent;

/// <summary>A duty of a victim pseudonym was recorded as done. <paramref name="What"/> is in words.</summary>
public sealed record VictimPseudonymChangedDomainEvent(Guid PseudonymId, Guid InvolvementId, string OwnerType, Guid OwnerId, string What) : DomainEvent;

/// <summary>A release copy of a record was started under a request. Names the record by id and number, nothing of its content.</summary>
public sealed record ReleaseCopyCreatedDomainEvent(
    Guid CopyId, Guid RequestId, int RequestYear, long RequestNumber, int Sequence, string Kind, Guid RecordId, long RecordNumber) : DomainEvent;

/// <summary>Decisions on a release copy were recorded; counts only.</summary>
public sealed record ReleaseCopyDecidedDomainEvent(Guid CopyId, Guid RequestId, int Sequence, int Decisions, int Confirmations) : DomainEvent;

/// <summary>A draft release copy was discarded.</summary>
public sealed record ReleaseCopyDiscardedDomainEvent(Guid CopyId, Guid RequestId, int Sequence) : DomainEvent;

/// <summary>
/// A letter to a request's requester was started, changed, made final, marked sent or thrown away (roadmap 3.4).
/// <paramref name="What"/> is in the application's words and never holds the requester's details, the address or the letter's text.
/// </summary>
public sealed record ReleaseLetterChangedDomainEvent(
    Guid LetterId, Guid RequestId, int RequestYear, long RequestNumber, int Sequence, string Kind, string What) : DomainEvent;

/// <summary>An agency's own wording of a kind of letter was changed, or its attorney's review marked. Names the kind, never the text.</summary>
public sealed record ReleaseLetterWordingChangedDomainEvent(Guid WordingId, string Kind, string What) : DomainEvent;
