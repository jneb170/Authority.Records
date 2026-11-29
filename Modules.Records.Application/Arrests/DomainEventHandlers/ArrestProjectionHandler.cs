using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="ArrestReadModel"/> in step with <see cref="Arrest"/>. Every event only names the arrest: the row
/// is written from the arrest as it stands (<see cref="ArrestReadModelSync"/>), so the outbox delivering an event
/// again, late or out of order cannot put older content back, bring back a deleted arrest or remove a restored one.
/// </summary>
public sealed class ArrestProjectionHandler :
    INotificationHandler<ArrestCreatedDomainEvent>,
    INotificationHandler<ArrestDetailsUpdatedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Arrest>>,
    INotificationHandler<ArrestSoftDeletedDomainEvent>,
    INotificationHandler<ArrestRestoredDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Arrest>>,
    INotificationHandler<RecordContentChangedDomainEvent<Arrest>>,
    INotificationHandler<LockReleasedDomainEvent<Arrest>>
{
    private readonly IApplicationDbContext _dbContext;

    public ArrestProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(ArrestCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.ArrestId, cancellationToken);

    public Task Handle(LifecycleStatusChangedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // ArrestReadModel carries no IsDeleted flag and the arrest read queries don't filter one, so a deleted arrest has
    // no row (as for citations and narratives); a restored one gets it back.
    public Task Handle(ArrestSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.ArrestId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the arrest a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid arrestId, CancellationToken cancellationToken)
        => ArrestReadModelSync.SyncAsync(_dbContext, arrestId, cancellationToken);
}
