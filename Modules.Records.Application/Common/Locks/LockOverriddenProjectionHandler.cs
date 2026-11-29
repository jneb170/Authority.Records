using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.Locations.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.Narratives.DomainEventHandlers;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// Moves the read models' lock holder to the user who took the lock over (issue #127), as each record type's
/// projection handler does for <see cref="LockAcquiredDomainEvent{TAggregate}"/>: the row is written from the record
/// as it stands, so the outbox's second dispatch, or a late one after the lock was released, is harmless.
/// </summary>
public sealed class LockOverriddenProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<LockOverriddenDomainEvent<Incident>>,
    INotificationHandler<LockOverriddenDomainEvent<Arrest>>,
    INotificationHandler<LockOverriddenDomainEvent<Citation>>,
    INotificationHandler<LockOverriddenDomainEvent<Name>>,
    INotificationHandler<LockOverriddenDomainEvent<Location>>,
    INotificationHandler<LockOverriddenDomainEvent<Narrative>>
{
    public Task Handle(LockOverriddenDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => IncidentReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ArrestReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => CitationReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Name> notification, CancellationToken cancellationToken)
        => NameReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Location> notification, CancellationToken cancellationToken)
        => LocationReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => NarrativeReadModelSync.SyncAsync(db, notification.AggregateId, cancellationToken);
}
