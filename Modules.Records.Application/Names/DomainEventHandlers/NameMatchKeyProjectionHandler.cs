using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="NameMatchKeyReadModel"/> in step with the Master Name Index. Every event
/// rebuilds all of a name's keys (primary, aliases, additional dates of birth and SIDs) from the
/// Name as it is now, and writes nothing when they already match, so a replayed or out-of-order
/// event is harmless.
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

    /// <summary>Only aliases, dates of birth and identifiers have keys; other detail changes nothing here.</summary>
    private Task RefreshForKindAsync(Guid nameId, string kind, CancellationToken cancellationToken) =>
        kind is NameProfileItemKinds.Alias or NameProfileItemKinds.AdditionalDateOfBirth or NameProfileItemKinds.Identifier
            ? RefreshAsync(nameId, cancellationToken)
            : Task.CompletedTask;

    private async Task RefreshAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var name = await _dbContext.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .Where(n => n.Id == nameId)
            .WithMatchDetail()
            .FirstOrDefaultAsync(cancellationToken);

        IReadOnlyList<NameMatchKeyReadModel> desired = [];
        if (name is not null && !name.IsDeleted && !name.IsRetired)
        {
            var stateIdTypeIds = await NameMatchKeyLoader.StateIdTypeIdsAsync(_dbContext, name.JurisdictionId, cancellationToken);
            desired = NameMatchKeyReadModel.KeysFor(name, stateIdTypeIds);
        }

        var existing = await _dbContext.NameMatchKeyReadModels
            .Where(k => k.NameId == nameId)
            .ToListAsync(cancellationToken);

        if (SameKeys(existing, desired))
            return;

        _dbContext.NameMatchKeyReadModels.RemoveRange(existing);
        _dbContext.NameMatchKeyReadModels.AddRange(desired);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static bool SameKeys(IReadOnlyCollection<NameMatchKeyReadModel> a, IReadOnlyCollection<NameMatchKeyReadModel> b) =>
        a.Count == b.Count && a.Select(k => k.Signature()).ToHashSet().SetEquals(b.Select(k => k.Signature()));
}
