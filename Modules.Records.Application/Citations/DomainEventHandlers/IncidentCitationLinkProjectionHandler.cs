using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// The link read model, and the incident's count of live citations (roadmap 1.3, D30): a deleted citation keeps its link
/// but leaves the count, and comes back to it when restored. The count is recomputed from the links each time, so every
/// handler here is idempotent.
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

        await LiveIncidentLinks.RefreshCountsAsync(_dbContext, [notification.IncidentId], cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(CitationUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.IncidentCitationLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (readModel is not null)
            _dbContext.IncidentCitationLinkReadModels.Remove(readModel);

        await LiveIncidentLinks.RefreshCountsAsync(_dbContext, [notification.IncidentId], cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    // A deleted citation leaves the count of every incident it is linked to; a restored one comes back to it.
    public Task Handle(CitationSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => RefreshIncidentsOfAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationRestoredDomainEvent notification, CancellationToken cancellationToken)
        => RefreshIncidentsOfAsync(notification.CitationId, cancellationToken);

    private async Task RefreshIncidentsOfAsync(Guid citationId, CancellationToken cancellationToken)
    {
        var incidentIds = await _dbContext.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.CitationId == citationId)
            .Select(l => l.IncidentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (incidentIds.Count == 0)
            return;

        await LiveIncidentLinks.RefreshCountsAsync(_dbContext, incidentIds, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
