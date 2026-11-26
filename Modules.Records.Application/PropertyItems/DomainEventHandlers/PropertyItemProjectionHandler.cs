using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="PropertyItemReadModel"/> in step with <see cref="PropertyItem"/>. Every event
/// copies the aggregate as it is now, so the handler is idempotent and a replayed event cannot
/// resurrect a deleted item or roll a correction back. A deleted item has no row; restoring it
/// writes the row again.
/// </summary>
public sealed class PropertyItemProjectionHandler :
    INotificationHandler<PropertyItemCreatedDomainEvent>,
    INotificationHandler<PropertyItemDetailsUpdatedDomainEvent>,
    INotificationHandler<PropertyItemSoftDeletedDomainEvent>,
    INotificationHandler<PropertyItemRestoredDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<PropertyItem>>,
    INotificationHandler<LockReleasedDomainEvent<PropertyItem>>,
    INotificationHandler<LockOverriddenDomainEvent<PropertyItem>>
{
    private readonly IApplicationDbContext _dbContext;

    public PropertyItemProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(PropertyItemCreatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.PropertyItemId, cancellationToken);

    public Task Handle(PropertyItemDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.PropertyItemId, cancellationToken);

    public Task Handle(PropertyItemSoftDeletedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.PropertyItemId, cancellationToken);

    public Task Handle(PropertyItemRestoredDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.PropertyItemId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<PropertyItem> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<PropertyItem> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<PropertyItem> notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.AggregateId, cancellationToken);

    private async Task RefreshAsync(Guid itemId, CancellationToken cancellationToken)
    {
        // Filters off: the row follows the aggregate whatever the reader's agency, and a deleted
        // item must be seen to remove its row.
        var item = await _dbContext.PropertyItems
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == itemId, cancellationToken);
        var readModel = await _dbContext.PropertyItemReadModels
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.Id == itemId, cancellationToken);

        if (item is null || item.IsDeleted)
        {
            if (readModel is null)
                return;
            _dbContext.PropertyItemReadModels.Remove(readModel);
        }
        else if (readModel is null)
        {
            _dbContext.PropertyItemReadModels.Add(PropertyItemReadModel.From(item));
        }
        else
        {
            readModel.Refresh(item);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
