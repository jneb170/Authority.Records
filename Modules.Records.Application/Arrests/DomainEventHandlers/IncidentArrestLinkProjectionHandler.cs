using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Keeps the incident–arrest link rows, and the incident row's arrest count. The count is not incremented or
/// decremented here: the incident's row is written again from the incident and its links as they stand
/// (<see cref="IncidentReadModelSync"/>), so a link event delivered again, late or out of order cannot miscount.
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
}
