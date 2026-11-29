using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Keeps the incident–citation link rows, and the incident row's citation count. The count is not incremented or
/// decremented here: the incident's row is written again from the incident and its links as they stand
/// (<see cref="IncidentReadModelSync"/>), so a link event delivered again, late or out of order cannot miscount.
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

    public async Task Handle(CitationLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
    {
        var exists = await _dbContext.IncidentCitationLinkReadModels
            .AnyAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (!exists)
        {
            var incident = await _dbContext.IncidentReadModels
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);

            _dbContext.IncidentCitationLinkReadModels.Add(IncidentCitationLinkReadModel.Create(
                id: notification.LinkId,
                jurisdictionId: notification.JurisdictionId,
                incidentId: notification.IncidentId,
                incidentRecordNumber: incident?.RecordNumber ?? 0,
                incidentNum: incident?.IncidentNum ?? string.Empty,
                citationId: notification.CitationId,
                linkedAtUtc: notification.OccurredOnUtc));
        }

        // Saves the link row with the incident's.
        await IncidentReadModelSync.SyncAsync(_dbContext, notification.IncidentId, cancellationToken);
    }

    public async Task Handle(CitationUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentCitationLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (readModel is not null)
            _dbContext.IncidentCitationLinkReadModels.Remove(readModel);

        // Saves the link row's removal with the incident's.
        await IncidentReadModelSync.SyncAsync(_dbContext, notification.IncidentId, cancellationToken);
    }
}
