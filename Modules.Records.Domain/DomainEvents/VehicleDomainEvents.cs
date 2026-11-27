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
