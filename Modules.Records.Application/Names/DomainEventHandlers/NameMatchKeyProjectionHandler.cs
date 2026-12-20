using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="NameMatchKeyReadModel"/> in step with the Master Name Index. Every event
/// rebuilds all of a name's keys (primary, aliases, additional dates of birth, SIDs and, for an organization, its
/// identifiers and premises: roadmap 1.13, D10) from the
/// Name as it is now (<see cref="NameMatchKeyReadModelSync"/>), and writes nothing when they already match, so a
/// replayed or out-of-order event is harmless.
/// </summary>
public sealed class NameMatchKeyProjectionHandler :
    INotificationHandler<NameCreatedDomainEvent>,
    INotificationHandler<NameDetailsUpdatedDomainEvent>,
    INotificationHandler<NameSoftDeletedDomainEvent>,
    INotificationHandler<NameRestoredDomainEvent>,
    INotificationHandler<NameProfileItemAddedDomainEvent>,
    INotificationHandler<NameProfileItemChangedDomainEvent>,
    INotificationHandler<NameProfileItemRemovedDomainEvent>,
    INotificationHandler<NameMergedDomainEvent>,
    INotificationHandler<NameUnmergedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public NameMatchKeyProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(NameCreatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.NameId, cancellationToken);

    public Task Handle(NameDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.NameId, cancellationToken);

    public Task Handle(NameSoftDeletedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.NameId, cancellationToken);

    public Task Handle(NameRestoredDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshAsync(notification.NameId, cancellationToken);

    public Task Handle(NameProfileItemAddedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshForKindAsync(notification.NameId, notification.Kind, cancellationToken);

    public Task Handle(NameProfileItemChangedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshForKindAsync(notification.NameId, notification.Kind, cancellationToken);

    public Task Handle(NameProfileItemRemovedDomainEvent notification, CancellationToken cancellationToken) =>
        RefreshForKindAsync(notification.NameId, notification.Kind, cancellationToken);

    /// <summary>A merge moves detail rows between the names and retires one: both sets of keys change.</summary>
    public async Task Handle(NameMergedDomainEvent notification, CancellationToken cancellationToken)
    {
        await RefreshAsync(notification.RetiredNameId, cancellationToken);
        await RefreshAsync(notification.SurvivorNameId, cancellationToken);
    }

    public async Task Handle(NameUnmergedDomainEvent notification, CancellationToken cancellationToken)
    {
        await RefreshAsync(notification.SurvivorNameId, cancellationToken);
        await RefreshAsync(notification.RetiredNameId, cancellationToken);
    }

    /// <summary>
    /// Only aliases, dates of birth, identifiers and addresses (an organization's premises rows, roadmap 1.13, D10) have keys;
    /// other detail changes nothing here. A person's address writes no key, and the sync then finds nothing to change.
    /// </summary>
    private Task RefreshForKindAsync(Guid nameId, string kind, CancellationToken cancellationToken) =>
        kind is NameProfileItemKinds.Alias or NameProfileItemKinds.AdditionalDateOfBirth or NameProfileItemKinds.Identifier
            or NameProfileItemKinds.Address
            ? RefreshAsync(nameId, cancellationToken)
            : Task.CompletedTask;

    private Task RefreshAsync(Guid nameId, CancellationToken cancellationToken) =>
        NameMatchKeyReadModelSync.SyncAsync(_dbContext, nameId, cancellationToken);
}
