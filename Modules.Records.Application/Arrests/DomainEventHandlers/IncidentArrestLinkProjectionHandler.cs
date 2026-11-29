using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Keeps the incident–arrest link rows, and the incident row's count of live arrests (roadmap 1.3, D30): a deleted
/// arrest keeps its link but leaves the count, and comes back to it when restored. The count is not incremented or
/// decremented here: the incident's row is written again from the incident and its links as they stand
/// (<see cref="IncidentReadModelSync"/>), so an event delivered again, late or out of order cannot miscount.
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

    public async Task Handle(ArrestLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
    {
        var exists = await _dbContext.IncidentArrestLinkReadModels
            .AnyAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (!exists)
        {
            var incident = await _dbContext.IncidentReadModels
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

            _dbContext.IncidentArrestLinkReadModels.Add(IncidentArrestLinkReadModel.Create(
                id: notification.LinkId,
                jurisdictionId: notification.JurisdictionId,
                incidentId: notification.IncidentId,
                incidentRecordNumber: incident?.RecordNumber ?? 0,
                incidentNum: incident?.IncidentNum ?? string.Empty,
                arrestId: notification.ArrestId,
                linkedAtUtc: notification.OccurredOnUtc));
        }

        // Saves the link row with the incident's.
        await IncidentReadModelSync.SyncAsync(_dbContext, notification.IncidentId, cancellationToken);
    }

    public async Task Handle(ArrestUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentArrestLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (readModel is not null)
            _dbContext.IncidentArrestLinkReadModels.Remove(readModel);

        // Saves the link row's removal with the incident's.
        await IncidentReadModelSync.SyncAsync(_dbContext, notification.IncidentId, cancellationToken);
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
