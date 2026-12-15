namespace Modules.Records.Domain.DomainEvents;

// Vehicle events carry ids and field names only: never a VIN, a plate, an owner-applied number or
// free text (roadmap 1.9, D21; master indices specification, rule 12).

// No agency: a shared vehicle's history is the jurisdiction's, and which agency entered it is not
// something the other agencies are told (roadmap 1.9, D20).
public sealed record VehicleCreatedDomainEvent(
    Guid VehicleId,
    Guid JurisdictionId) : DomainEvent;

public sealed record VehicleDetailsUpdatedDomainEvent(
    Guid VehicleId,
    IReadOnlyList<string> ChangedFields,
    Guid UserId) : DomainEvent;

public sealed record VehicleSoftDeletedDomainEvent(
    Guid VehicleId,
    Guid UserId) : DomainEvent;

public sealed record VehicleRestoredDomainEvent(
    Guid VehicleId,
    Guid UserId) : DomainEvent;

public sealed record VehiclePlateRecordedDomainEvent(
    Guid VehicleId,
    Guid PlateId,
    Guid UserId) : DomainEvent;

public sealed record VehiclePlateEndedDomainEvent(
    Guid VehicleId,
    Guid PlateId,
    Guid UserId) : DomainEvent;

public sealed record VehiclePlateRemovedDomainEvent(
    Guid VehicleId,
    Guid PlateId,
    Guid UserId) : DomainEvent;

// Person links (D5): the name is an id, the role a fixed code. The source report is never in an event (D20).
public sealed record VehiclePersonLinkedDomainEvent(
    Guid VehicleId,
    Guid LinkId,
    Guid NameId,
    string Role,
    Guid UserId) : DomainEvent;

public sealed record VehiclePersonLinkEndedDomainEvent(
    Guid VehicleId,
    Guid LinkId,
    Guid UserId) : DomainEvent;

public sealed record VehiclePersonLinkRemovedDomainEvent(
    Guid VehicleId,
    Guid LinkId,
    Guid UserId) : DomainEvent;

/// <summary>A name merge or unmerge moved a person link to another name (D5).</summary>
public sealed record VehiclePersonLinkMovedDomainEvent(
    Guid VehicleId,
    Guid LinkId,
    Guid FromNameId,
    Guid ToNameId,
    Guid? MergeId,
    Guid UserId) : DomainEvent;

// Status entries (D6) are the recording agency's: ids only, never the remarks or the source report. A removal carries
// its reason, as a void's does, so the agency's audit trail alone shows why a status (perhaps a hold) was taken out.
public sealed record VehicleStatusRecordedDomainEvent(
    Guid EntryId,
    Guid VehicleId,
    Guid StatusId,
    Guid UserId) : DomainEvent;

public sealed record VehicleStatusRemovedDomainEvent(
    Guid EntryId,
    Guid VehicleId,
    Guid UserId,
    string Reason) : DomainEvent;

/// <summary>
/// What a report says about a vehicle on it changed (roadmap 1.9, D12). Field names only: never a plate, the damage or
/// the remarks, and no driver or owner id (the names travel in <see cref="NameLinkMovedDomainEvent"/> only on a move).
/// </summary>
public sealed record VehicleInvolvementDetailsUpdatedDomainEvent(
    Guid InvolvementId,
    Guid VehicleId,
    string OwnerType,
    Guid OwnerId,
    IReadOnlyList<string> ChangedFields,
    Guid UserId) : DomainEvent;

/// <summary>The report's copy of a vehicle was replaced with the vehicle as it is now (roadmap 1.9, D12).</summary>
public sealed record ReportVehicleSnapshotRefreshedDomainEvent(
    Guid InvolvementId,
    Guid VehicleId,
    string OwnerType,
    Guid OwnerId,
    Guid UserId) : DomainEvent;

/// <summary>
/// An issued citation's vehicle was linked to an index vehicle (roadmap 1.9, D16), by the indexer (<paramref name="UserId"/>
/// empty) or a user. Ids and who only: never the plate, make or year the link read (D21).
/// </summary>
public sealed record CitationVehicleLinkedDomainEvent(
    Guid LinkId,
    Guid CitationId,
    Guid VehicleId,
    string LinkedBy,
    Guid UserId) : DomainEvent;

/// <summary>
/// A citation's vehicle link took another state than linked: ambiguous or failed with its reason code, not indexable, off, or
/// handed back to the indexer (pending). Ids, the state and who only (D21).
/// </summary>
public sealed record CitationVehicleLinkStateChangedDomainEvent(
    Guid LinkId,
    Guid CitationId,
    string State,
    string? FailureCode,
    string LinkedBy,
    Guid UserId) : DomainEvent;
