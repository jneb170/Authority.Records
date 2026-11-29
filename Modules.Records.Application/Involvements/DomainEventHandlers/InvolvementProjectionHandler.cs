using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Involvements.DomainEventHandlers;

/// <summary>
/// Projects involvements of every index into <see cref="InvolvementReadModel"/>. Each event
/// refreshes the row from the involvement as it is now (<see cref="InvolvementReadModelSync"/>), rather than
/// applying the event's payload, so a replayed or out-of-order event (the outbox can deliver again what was already
/// dispatched in-process) can never resurrect an unlinked involvement or undo a later change.
/// </summary>
public sealed class InvolvementProjectionHandler :
    INotificationHandler<InvolvementLinkedDomainEvent>,
    INotificationHandler<InvolvementUpdatedDomainEvent>,
    INotificationHandler<InvolvementUnlinkedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public InvolvementProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(InvolvementLinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    public Task Handle(InvolvementUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    public Task Handle(InvolvementUnlinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.IndexType, notification.InvolvementId, cancellationToken);

    private Task RefreshAsync(string indexType, Guid involvementId, CancellationToken cancellationToken) =>
        InvolvementReadModelSync.SyncAsync(_dbContext, indexType, involvementId, cancellationToken);
}
