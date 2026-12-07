namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// The upgrade to the default role set kept a role an agency had not changed on its legacy basis (roadmap 1.3 PR 6, D26): it
/// holds what it held by default before the default role set together with its default. <see cref="Kept"/> names, as
/// stored grants, what that gives beyond the default at the time, so the audit log shows what the agency kept.
/// </summary>
public sealed record AgencyRoleKeptOnLegacyBasisDomainEvent(
    Guid AgencyRoleId,
    Guid JurisdictionId,
    Guid AgencyId,
    string RoleName,
    string[] Kept)
    : DomainEvent;
