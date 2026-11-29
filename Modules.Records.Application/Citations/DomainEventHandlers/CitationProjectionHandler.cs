using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="CitationReadModel"/> in step with <see cref="Citation"/>. Every event only names the citation: the
/// row is written from the citation as it stands (<see cref="CitationReadModelSync"/>), so the outbox delivering an
/// event again, late or out of order cannot put older content back, bring back a deleted citation or remove a
/// restored one.
/// </summary>
public sealed class CitationProjectionHandler :
    INotificationHandler<CitationCreatedDomainEvent>,
    INotificationHandler<CitationDetailsUpdatedDomainEvent>,
    INotificationHandler<CitationIssuedDomainEvent>,
    INotificationHandler<CitationSoftDeletedDomainEvent>,
    INotificationHandler<CitationRestoredDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Citation>>,
    INotificationHandler<RecordContentChangedDomainEvent<Citation>>,
    INotificationHandler<LockReleasedDomainEvent<Citation>>
{
    private readonly IApplicationDbContext _dbContext;

    public CitationProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(CitationCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationIssuedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.CitationId, cancellationToken);

    // The citation read model carries no IsDeleted flag and the read queries don't filter one, so a deleted citation
    // has no row; a restored one gets it back.
    public Task Handle(CitationSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.CitationId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the citation a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid citationId, CancellationToken cancellationToken)
        => CitationReadModelSync.SyncAsync(_dbContext, citationId, cancellationToken);
}
