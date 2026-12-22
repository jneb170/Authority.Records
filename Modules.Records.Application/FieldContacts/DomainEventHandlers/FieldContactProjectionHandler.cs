using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.FieldContacts.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="FieldContactReadModel"/> in step with <see cref="FieldContact"/> (roadmap 1.17). Every event only names
/// the contact: the row is written from the contact as it stands (<see cref="FieldContactReadModelSync"/>). A change of
/// what the contact says arrives as <see cref="RecordContentChangedDomainEvent{TAggregate}"/>, whatever event the change
/// itself raises; a move to another unit is <c>RecordOwningUnitProjectionHandler</c>'s.
/// </summary>
public sealed class FieldContactProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<FieldContactCreatedDomainEvent>,
    INotificationHandler<FieldContactSoftDeletedDomainEvent>,
    INotificationHandler<FieldContactRestoredDomainEvent>,
    INotificationHandler<RecordContentChangedDomainEvent<FieldContact>>,
    INotificationHandler<LockAcquiredDomainEvent<FieldContact>>,
    INotificationHandler<LockReleasedDomainEvent<FieldContact>>,
    INotificationHandler<LockOverriddenDomainEvent<FieldContact>>
{
    public Task Handle(FieldContactCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.FieldContactId, cancellationToken);

    public Task Handle(FieldContactSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.FieldContactId, cancellationToken);

    public Task Handle(FieldContactRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.FieldContactId, cancellationToken);

    public Task Handle(RecordContentChangedDomainEvent<FieldContact> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<FieldContact> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<FieldContact> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<FieldContact> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid fieldContactId, CancellationToken cancellationToken)
        => FieldContactReadModelSync.SyncAsync(db, fieldContactId, cancellationToken);
}
