namespace Modules.Records.Domain.DomainEvents;

/// <summary>A shift was created or changed (roadmap 1.3). <see cref="Change"/> is one of <see cref="OrgUnitChanges"/>.</summary>
public sealed record ShiftChangedDomainEvent(
    Guid ShiftId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Description)
    : DomainEvent;
