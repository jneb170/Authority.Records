namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A person's details on a report changed: statement taken, estimated age. The description at
/// the time is free text, so the event says only whether it changed.
/// </summary>
public sealed record ReportPersonDetailsUpdatedDomainEvent(
    Guid InvolvementId,
    Guid NameId,
    string OwnerType,
    Guid OwnerId,
    bool? StatementTaken,
    int? EstimatedAgeLow,
    int? EstimatedAgeHigh,
    bool DescriptionChanged,
    Guid UserId) : DomainEvent;

/// <summary>
/// The report's copy of a person was replaced with the name record as it is now. Carries ids
/// only: the copied values stay on the involvement.
/// </summary>
public sealed record ReportPersonSnapshotRefreshedDomainEvent(
    Guid InvolvementId,
    Guid NameId,
    string OwnerType,
    Guid OwnerId,
    Guid UserId) : DomainEvent;
