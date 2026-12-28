namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An incident, arrest, citation or field contact was moved to another of its agency's units (roadmap 1.3). <see cref="RecordType"/>
/// is an <see cref="Common.InvolvementOwnerTypes"/> value or <see cref="Entities.FieldContact.RecordType"/>; <see cref="PreviousUnitId"/> is null for a record that had none.
/// <see cref="UnitName"/> is the new unit's name when it moved, for the audit log.
/// </summary>
public sealed record RecordOwningUnitChangedDomainEvent(
    Guid RecordId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RecordType,
    long RecordNumber,
    Guid? PreviousUnitId,
    Guid UnitId,
    string UnitName,
    string? PreviousUnitName = null)
    : DomainEvent;
