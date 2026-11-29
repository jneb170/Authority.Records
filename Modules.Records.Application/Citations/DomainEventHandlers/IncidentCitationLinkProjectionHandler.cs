using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Keeps the incident–citation link rows, and the incident row's citation count. Both are written from what stands
/// now, and an event only says which link and which incident to look at: the link's row is there while the link is
/// (<see cref="IncidentCitationLinkReadModelSync"/>), and the incident's row is written again from the incident and
/// its links (<see cref="IncidentReadModelSync"/>). So a link event delivered again, late or out of order can neither
/// miscount nor bring back the row of a link that was removed.
/// </summary>
public sealed class IncidentCitationLinkProjectionHandler :
    INotificationHandler<CitationLinkedToIncidentDomainEvent>,
    INotificationHandler<CitationUnlinkedFromIncidentDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public IncidentCitationLinkProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(CitationLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.IncidentId, cancellationToken);

    public Task Handle(CitationUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.IncidentId, cancellationToken);

    private async Task SyncAsync(Guid linkId, Guid incidentId, CancellationToken cancellationToken)
    {
        await IncidentCitationLinkReadModelSync.SyncAsync(_dbContext, linkId, cancellationToken);
        await IncidentReadModelSync.SyncAsync(_dbContext, incidentId, cancellationToken);
    }
}
