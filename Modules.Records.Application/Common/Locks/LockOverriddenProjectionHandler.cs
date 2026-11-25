using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// Moves the read models' lock holder to the user who took the lock over (issue #127), as each
/// record type's projection handler does for <see cref="LockAcquiredDomainEvent{TAggregate}"/>.
/// Setting the holder again is idempotent, so the outbox's second dispatch is harmless.
/// </summary>
public sealed class LockOverriddenProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<LockOverriddenDomainEvent<Incident>>,
    INotificationHandler<LockOverriddenDomainEvent<Arrest>>,
    INotificationHandler<LockOverriddenDomainEvent<Citation>>,
    INotificationHandler<LockOverriddenDomainEvent<Name>>,
    INotificationHandler<LockOverriddenDomainEvent<Location>>,
    INotificationHandler<LockOverriddenDomainEvent<Narrative>>
{
    public async Task Handle(LockOverriddenDomainEvent<Incident> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.IncidentReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockOverriddenDomainEvent<Arrest> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.ArrestReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockOverriddenDomainEvent<Citation> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.CitationReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockOverriddenDomainEvent<Name> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.NameReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockOverriddenDomainEvent<Location> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.LocationReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(LockOverriddenDomainEvent<Narrative> notification, CancellationToken cancellationToken)
    {
        var readModel = await db.NarrativeReadModels.FirstOrDefaultAsync(r => r.Id == notification.AggregateId, cancellationToken);
        if (readModel is null) return;
        readModel.ApplyLockAcquired(notification.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }
}
