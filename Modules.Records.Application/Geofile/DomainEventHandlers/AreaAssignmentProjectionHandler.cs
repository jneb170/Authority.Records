using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Geofile.DomainEventHandlers;

/// <summary>
/// Queues a location that was added or changed to be placed in its areas again (roadmap 1.12, D18), whoever saved it and however, where an
/// agency of its jurisdiction has a layer in use. Delivered twice, it is placed twice, with the same result.
/// </summary>
public sealed class AreaAssignmentProjectionHandler(IApplicationDbContext db) : INotificationHandler<RecordContentChangedDomainEvent<Location>>
{
    public async Task Handle(RecordContentChangedDomainEvent<Location> notification, CancellationToken cancellationToken)
    {
        // Every agency's layers: the location is theirs too.
        using var system = SystemAccess.Begin();
        var jurisdictionId = await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => l.Id == notification.AggregateId)
            .Select(l => (Guid?)l.JurisdictionId)
            .FirstOrDefaultAsync(cancellationToken);
        if (jurisdictionId is not { } jurisdiction
            || !await db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(v => v.JurisdictionId == jurisdiction && v.Status != AreaVersionStatuses.Draft, cancellationToken))
            return;
        db.AreaWorkQueue.Add(new AreaWorkQueueEntry(jurisdiction, notification.AggregateId, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
    }
}
