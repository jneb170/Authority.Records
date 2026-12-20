using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An organization's type or closed date changed (roadmap 1.13, D2, D5), with the values before and after: fixed codes and a
/// calendar date, nothing that identifies a person. Projections read the name as it stands.
/// </summary>
public sealed record NameOrganizationDetailsChangedDomainEvent(
    Guid NameId,
    string? OrganizationTypeCode,
    DateOnly? ClosedOn,
    string? PreviousOrganizationTypeCode,
    DateOnly? PreviousClosedOn,
    Guid UserId) : DomainEvent;
