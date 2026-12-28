using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Organization;

/// <summary>
/// Drops the agency's cached structure when its <c>OrganizationScope</c> setting (roadmap 1.3, PR 5), its
/// <c>NondisclosureAccess</c> setting (roadmap 1.20; 3.3 D15), a retention period of its field contacts or its time zone (roadmap 1.17,
/// D19) is set, reset or imported: who sees a record reads them from that
/// cache (<see cref="IUserOrganization.ScopesByUnit"/>, <see cref="IUserOrganization.NondisclosureByPermissionOnly"/>,
/// <see cref="IUserOrganization.FieldContactCutoffs"/>), so a
/// change applies at once rather than when the cache expires. Forgetting a cache twice does no harm, so a replay is safe.
/// </summary>
public sealed class OrganizationScopeChangedHandler(IUserOrganization organization) :
    INotificationHandler<AgencyConfigurationSetDomainEvent>,
    INotificationHandler<AgencyConfigurationDeletedDomainEvent>
{
    public Task Handle(AgencyConfigurationSetDomainEvent notification, CancellationToken cancellationToken)
        => ForgetAsync(notification.AgencyId, notification.Key);

    public Task Handle(AgencyConfigurationDeletedDomainEvent notification, CancellationToken cancellationToken)
        => ForgetAsync(notification.AgencyId, notification.Key);

    private Task ForgetAsync(Guid agencyId, string key)
    {
        if (key is ConfigurationKeys.OrganizationScope or ConfigurationKeys.NondisclosureAccess
                or ConfigurationKeys.FieldContactRetentionMonths or ConfigurationKeys.FieldContactJuvenileRetentionMonths
                or ConfigurationKeys.TimeZoneId
            && agencyId != Guid.Empty)
            organization.Invalidate(agencyId);
        return Task.CompletedTask;
    }
}
