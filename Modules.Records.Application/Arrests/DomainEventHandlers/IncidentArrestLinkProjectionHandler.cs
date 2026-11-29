using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Keeps the incident–arrest link rows, and the incident row's count of live arrests (roadmap 1.3, D30): a deleted
/// arrest keeps its link but leaves the count, and comes back to it when restored. Both are written from what stands
/// now, and an event only says which link and which incident to look at: the link's row is there while the link is
/// (<see cref="IncidentArrestLinkReadModelSync"/>), and the incident's row is written again from the incident and its
/// links (<see cref="IncidentReadModelSync"/>). So an event delivered again, late or out of order can neither
/// miscount nor bring back the row of a link that was removed.
/// </summary>
public sealed class IncidentArrestLinkProjectionHandler :
    INotificationHandler<ArrestLinkedToIncidentDomainEvent>,
    INotificationHandler<ArrestUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<ArrestSoftDeletedDomainEvent>,
    INotificationHandler<ArrestRestoredDomainEvent>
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

    // A deleted arrest leaves the count of every incident it is linked to; a restored one comes back to it.
    public Task Handle(ArrestSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncIncidentsOfAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncIncidentsOfAsync(notification.ArrestId, cancellationToken);

    private async Task SyncIncidentsOfAsync(Guid arrestId, CancellationToken cancellationToken)
    {
        var incidentIds = await _dbContext.IncidentArrestLinks
            .AsNoTracking()
            .Where(l => l.ArrestId == arrestId)
            .Select(l => l.IncidentId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var incidentId in incidentIds)
            await IncidentReadModelSync.SyncAsync(_dbContext, incidentId, cancellationToken);
    }
}
