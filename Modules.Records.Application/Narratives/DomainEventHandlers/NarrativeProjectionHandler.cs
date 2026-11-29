using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.DomainEventHandlers;

/// <summary>
/// Projects Narrative + NarrativeLink domain events into their read models. The narrative's own events only name the
/// narrative: its row is written from the narrative as it stands (<see cref="NarrativeReadModelSync"/>), so the outbox
/// delivering an event again, late or out of order cannot put older content back, bring back a deleted narrative or
/// remove a restored one. Content is re-read from the aggregate rather than carried on the event, so large narrative
/// bodies don't bloat the outbox/audit payload.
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

    public async Task Handle(NarrativeLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
    {
        var exists = await _dbContext.NarrativeLinkReadModels
            .AnyAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (exists) return;

        _dbContext.NarrativeLinkReadModels.Add(NarrativeLinkReadModel.Create(
            notification.LinkId, notification.JurisdictionId, notification.NarrativeId,
            notification.OwnerType, notification.OwnerId, notification.DisplayOrder, notification.OccurredOnUtc,
            notification.IsSupplement));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(NarrativeUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
    {
        var link = await _dbContext.NarrativeLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);
        if (link is null) return;

        _dbContext.NarrativeLinkReadModels.Remove(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public Task Handle(LockAcquiredDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the narrative a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Narrative> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    private Task<Narrative?> SyncAsync(Guid narrativeId, CancellationToken cancellationToken)
        => NarrativeReadModelSync.SyncAsync(_dbContext, narrativeId, cancellationToken);

    /// <summary>
    /// The narrative's row, and its link rows by whether the narrative is deleted now: a deleted narrative's links
    /// leave the owners' lists, and a restored one's come back from the (never-deleted) link aggregates. Decided by
    /// the narrative's state, not by which event arrived, so a delete delivered again after the restore leaves them.
    /// </summary>
    private async Task SyncWithLinksAsync(Guid narrativeId, CancellationToken cancellationToken)
    {
        var narrative = await SyncAsync(narrativeId, cancellationToken);
        if (narrative is null) return;

        if (narrative.IsDeleted)
        {
            var linkRows = await _dbContext.NarrativeLinkReadModels
                .Where(l => l.NarrativeId == narrativeId)
                .ToListAsync(cancellationToken);
            _dbContext.NarrativeLinkReadModels.RemoveRange(linkRows);
        }
        else
        {
            var links = await _dbContext.NarrativeLinks
                .AsNoTracking()
                .Where(l => l.NarrativeId == narrativeId)
                .ToListAsync(cancellationToken);

            foreach (var link in links)
            {
                var linkExists = await _dbContext.NarrativeLinkReadModels
                    .AnyAsync(l => l.Id == link.Id, cancellationToken);
                if (!linkExists)
                    _dbContext.NarrativeLinkReadModels.Add(NarrativeLinkReadModel.Create(
                        link.Id, link.JurisdictionId, link.NarrativeId,
                        link.OwnerType, link.OwnerId, link.DisplayOrder, link.LinkedAtUtc, link.IsSupplement));
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
