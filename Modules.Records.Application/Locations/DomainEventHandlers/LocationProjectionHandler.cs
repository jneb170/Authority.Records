using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="LocationReadModel"/> in step with <see cref="Location"/>. Every event only names the location: the
/// row is written from the location as it stands (<see cref="LocationReadModelSync"/>), so the outbox delivering an
/// event again, late or out of order cannot put older content back, bring back a deleted location or remove a
/// restored one.
/// </summary>
public sealed class LocationProjectionHandler :
    INotificationHandler<LocationCreatedDomainEvent>,
    INotificationHandler<LocationDetailsUpdatedDomainEvent>,
    INotificationHandler<LocationVerifiedDomainEvent>,
    INotificationHandler<LocationSoftDeletedDomainEvent>,
    INotificationHandler<LocationRestoredDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Location>>,
    INotificationHandler<RecordContentChangedDomainEvent<Location>>,
    INotificationHandler<LockReleasedDomainEvent<Location>>
{
    private readonly IApplicationDbContext _dbContext;

    public LocationProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(LocationCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LocationId, cancellationToken);

    public Task Handle(LocationDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LocationId, cancellationToken);

    public Task Handle(LocationVerifiedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LocationId, cancellationToken);

    // LocationReadModel has no IsDeleted flag, so a deleted location has no row; a restored one gets it back, or the
    // location would stay invisible in the MLI despite being live.
    public Task Handle(LocationSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LocationId, cancellationToken);

    public Task Handle(LocationRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LocationId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Location> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Location> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the location a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Location> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid locationId, CancellationToken cancellationToken)
        => LocationReadModelSync.SyncAsync(_dbContext, locationId, cancellationToken);
}
