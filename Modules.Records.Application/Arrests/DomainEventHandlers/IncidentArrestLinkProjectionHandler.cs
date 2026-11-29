using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Keeps the incident–arrest link rows, and the incident row's arrest count. Both are written from what stands now,
/// and an event only says which link and which incident to look at: the link's row is there while the link is
/// (<see cref="IncidentArrestLinkReadModelSync"/>), and the incident's row is written again from the incident and its
/// links (<see cref="IncidentReadModelSync"/>). So a link event delivered again, late or out of order can neither
/// miscount nor bring back the row of a link that was removed.
/// </summary>
public sealed class IncidentArrestLinkProjectionHandler :
    INotificationHandler<ArrestLinkedToIncidentDomainEvent>,
    INotificationHandler<ArrestUnlinkedFromIncidentDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public IncidentArrestLinkProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(ArrestLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.IncidentId, cancellationToken);

    public Task Handle(ArrestUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.IncidentId, cancellationToken);

    private async Task SyncAsync(Guid linkId, Guid incidentId, CancellationToken cancellationToken)
    {
        await IncidentArrestLinkReadModelSync.SyncAsync(_dbContext, linkId, cancellationToken);
        await IncidentReadModelSync.SyncAsync(_dbContext, incidentId, cancellationToken);
    }
}
