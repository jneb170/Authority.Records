using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Organization;

/// <summary>
/// Drops the agency's cached structure when its <c>OrganizationScope</c> setting is set, reset or imported (roadmap 1.3,
/// PR 5): unit and division scope read the setting from that cache (<see cref="IUserOrganization.ScopesByUnit"/>), so a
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
        if (key == ConfigurationKeys.OrganizationScope && agencyId != Guid.Empty)
            organization.Invalidate(agencyId);
        return Task.CompletedTask;
    }
}
