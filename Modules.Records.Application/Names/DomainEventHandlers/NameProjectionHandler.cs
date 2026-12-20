using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="NameReadModel"/> in step with <see cref="Name"/>. Every event only names the name: the row is
/// written from the name as it stands (<see cref="NameReadModelSync"/>), so the outbox delivering an event again, late
/// or out of order cannot put older content back, bring back a deleted name or remove a restored one. The details
/// event carries no SSN or modus operandi (#121); the sync reads them from the name like everything else.
/// </summary>
public sealed class NameProjectionHandler :
    INotificationHandler<NameCreatedDomainEvent>,
    INotificationHandler<NameDetailsUpdatedDomainEvent>,
    INotificationHandler<NameSoftDeletedDomainEvent>,
    INotificationHandler<NameRestoredDomainEvent>,
    INotificationHandler<NameDescriptorsRecordedDomainEvent>,
    INotificationHandler<NameOrganizationDetailsChangedDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Name>>,
    INotificationHandler<RecordContentChangedDomainEvent<Name>>,
    INotificationHandler<LockReleasedDomainEvent<Name>>,
    INotificationHandler<NameMergedDomainEvent>,
    INotificationHandler<NameUnmergedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public NameProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(NameCreatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    public Task Handle(NameDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    // A name's row is removed while it is deleted (NameReadModel has no IsDeleted flag) and written again on restore.
    public Task Handle(NameSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    public Task Handle(NameRestoredDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    // A dated description may or may not have changed the current one (a backdated entry doesn't); the sync copies
    // the current one.
    public Task Handle(NameDescriptorsRecordedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    public Task Handle(NameOrganizationDetailsChangedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.NameId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Name> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Name> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Every save that gives the name a new content version, whatever its other events said or left out (a change
    // kept in another table): the row takes the new version with the content it belongs to.
    public Task Handle(RecordContentChangedDomainEvent<Name> notification, CancellationToken cancellationToken)
        => SyncAsync(notification.AggregateId, cancellationToken);

    // Whether the retired name is retired, and into which record, and what the survivor holds, as both stand.
    public async Task Handle(NameMergedDomainEvent notification, CancellationToken cancellationToken)
    {
        await SyncAsync(notification.RetiredNameId, cancellationToken);
        await SyncAsync(notification.SurvivorNameId, cancellationToken);
    }

    public async Task Handle(NameUnmergedDomainEvent notification, CancellationToken cancellationToken)
    {
        await SyncAsync(notification.RetiredNameId, cancellationToken);
        await SyncAsync(notification.SurvivorNameId, cancellationToken);
    }

    private Task SyncAsync(Guid nameId, CancellationToken cancellationToken)
        => NameReadModelSync.SyncAsync(_dbContext, nameId, cancellationToken);
}
