using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.DomainEventHandlers;

/// <summary>
/// Projects Narrative + NarrativeLink domain events into their read models. An event only names the narrative or the
/// link: the narrative's row is written from the narrative as it stands (<see cref="NarrativeReadModelSync"/>) and a
/// link's row from the link and its narrative (<see cref="NarrativeLinkReadModelSync"/>), so the outbox delivering
/// an event again, late or out of order cannot put older content back, bring back a deleted narrative or its place
/// in an owner's list, or remove a restored one. Content is re-read from the aggregate rather than carried on the
/// event, so large narrative bodies don't bloat the outbox/audit payload.
/// </summary>
public sealed class NarrativeProjectionHandler :
    INotificationHandler<NarrativeCreatedDomainEvent>,
    INotificationHandler<NarrativeContentUpdatedDomainEvent>,
    INotificationHandler<NarrativeSoftDeletedDomainEvent>,
    INotificationHandler<NarrativeRestoredDomainEvent>,
    INotificationHandler<NarrativeLinkedToOwnerDomainEvent>,
    INotificationHandler<NarrativeUnlinkedFromOwnerDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Narrative>>,
    INotificationHandler<RecordContentChangedDomainEvent<Narrative>>,
    INotificationHandler<LockReleasedDomainEvent<Narrative>>
{
    private readonly IApplicationDbContext _dbContext;

    public NarrativeProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(NarrativeCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeContentUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncWithLinksAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncWithLinksAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
        => NarrativeLinkReadModelSync.SyncAsync(_dbContext, notification.LinkId, cancellationToken);

    public Task Handle(NarrativeUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
        => NarrativeLinkReadModelSync.SyncAsync(_dbContext, notification.LinkId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the narrative a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task SyncAsync(Guid narrativeId, CancellationToken cancellationToken)
        => NarrativeReadModelSync.SyncAsync(_dbContext, narrativeId, cancellationToken);

    /// <summary>
    /// The narrative's row, and its link rows (<see cref="NarrativeLinkReadModelSync"/>): a deleted narrative's links
    /// leave the owners' lists, and a restored one's come back. Each row is decided by the narrative's state, not by
    /// which event arrived, so a delete delivered again after the restore leaves them.
    /// </summary>
    private async Task SyncWithLinksAsync(Guid narrativeId, CancellationToken cancellationToken)
    {
        await SyncAsync(narrativeId, cancellationToken);
        await NarrativeLinkReadModelSync.SyncForNarrativeAsync(_dbContext, narrativeId, cancellationToken);
    }
}
