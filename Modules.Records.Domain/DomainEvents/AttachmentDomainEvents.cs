namespace Modules.Records.Domain.DomainEvents;

// The change rows of an attachment (roadmap 1.8, D21 and D22). Each names the owner, the sequence and what the uploader
// typed; none carries the file's original name or any of its bytes, because a file name is where a protected victim's
// name is most likely typed. AttachmentTitle, AttachmentDescription and RemovedReason are typed text, scrubbed in the row
// as a narrative's reason is (AuditLogEntryFactory.TypedTextProperties).

/// <summary>A file was attached to a record.</summary>
public sealed record AttachmentAddedDomainEvent(
    Guid AttachmentId,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    string? TypeCode,
    string AttachmentTitle,
    string? AttachmentDescription,
    DateTime? TakenAtUtc,
    string FileKind,
    long SizeBytes,
    string Sha256,
    Guid UserId) : DomainEvent;

/// <summary>An attachment's type, title, description or taken-at changed; the file did not.</summary>
public sealed record AttachmentDetailsChangedDomainEvent(
    Guid AttachmentId,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    string? TypeCode,
    string AttachmentTitle,
    string? AttachmentDescription,
    DateTime? TakenAtUtc,
    Guid UserId) : DomainEvent;

/// <summary>An attachment added in error was removed, with the reason given.</summary>
public sealed record AttachmentRemovedDomainEvent(
    Guid AttachmentId,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    string RemovedReason,
    Guid UserId) : DomainEvent;

/// <summary>A removed attachment was put back on its record.</summary>
public sealed record AttachmentRestoredDomainEvent(
    Guid AttachmentId,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    Guid UserId) : DomainEvent;
