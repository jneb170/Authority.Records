using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Keeps the incident–citation link rows, and the incident row's count of live citations (roadmap 1.3, D30): a deleted
/// citation keeps its link but leaves the count, and comes back to it when restored. Both are written from what stands
/// now, and an event only says which link and which incident to look at: the link's row is there while the link is
/// (<see cref="IncidentCitationLinkReadModelSync"/>), and the incident's row is written again from the incident and its
/// links (<see cref="IncidentReadModelSync"/>). So an event delivered again, late or out of order can neither
/// miscount nor bring back the row of a link that was removed.
/// </summary>
public sealed class IncidentCitationLinkProjectionHandler :
    INotificationHandler<CitationLinkedToIncidentDomainEvent>,
    INotificationHandler<CitationUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<CitationSoftDeletedDomainEvent>,
    INotificationHandler<CitationRestoredDomainEvent>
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

    // A deleted citation leaves the count of every incident it is linked to; a restored one comes back to it.
    public Task Handle(CitationSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncIncidentsOfAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncIncidentsOfAsync(notification.CitationId, cancellationToken);

    private async Task SyncIncidentsOfAsync(Guid citationId, CancellationToken cancellationToken)
    {
        var incidentIds = await _dbContext.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.CitationId == citationId)
            .Select(l => l.IncidentId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var incidentId in incidentIds)
            await IncidentReadModelSync.SyncAsync(_dbContext, incidentId, cancellationToken);
    }
}
