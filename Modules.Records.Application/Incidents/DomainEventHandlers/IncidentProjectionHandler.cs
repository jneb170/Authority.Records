using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="IncidentReadModel"/> in step with <see cref="Incident"/>. Every event only names the incident:
/// the row is written from the incident as it stands (<see cref="IncidentReadModelSync"/>), so the outbox delivering an
/// event again, late or out of order cannot put older content back, and replaying any of them is idempotent.
/// </summary>
public sealed class IncidentProjectionHandler :
    INotificationHandler<IncidentCreatedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Incident>>,
    INotificationHandler<IncidentSoftDeletedDomainEvent>,
    INotificationHandler<IncidentRestoredDomainEvent>,
    INotificationHandler<IncidentVoidedDomainEvent>,
    INotificationHandler<IncidentReopenedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<IncidentNumberCorrectedDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Incident>>,
    INotificationHandler<RecordContentChangedDomainEvent<Incident>>,
    INotificationHandler<LockReleasedDomainEvent<Incident>>,
    INotificationHandler<IncidentReviewSubmittedDomainEvent>,
    INotificationHandler<IncidentReviewWithdrawnDomainEvent>,
    INotificationHandler<IncidentReviewApprovedDomainEvent>,
    INotificationHandler<IncidentReviewReturnedDomainEvent>,
    INotificationHandler<IncidentAmendedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public IncidentProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(IncidentCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentNumberCorrectedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    // Opening, closing and reopening also move the review state (roadmap 1.1); the sync copies both.
    public Task Handle(LifecycleStatusChangedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // A deleted incident keeps its row, flagged deleted.
    public Task Handle(IncidentSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    // The status itself is moved by the LifecycleStatusChangedDomainEvent raised with it; both copy the incident.
    public Task Handle(IncidentReopenedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentVoidedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewSubmittedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewWithdrawnDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewApprovedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewReturnedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    // An amendment under RequiresReapproval sends the report back for approval (1.1 PR 3c); the sync copies it.
    public Task Handle(IncidentAmendedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.IncidentId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the incident a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid incidentId, CancellationToken cancellationToken)
        => IncidentReadModelSync.SyncAsync(_dbContext, incidentId, cancellationToken);
}
