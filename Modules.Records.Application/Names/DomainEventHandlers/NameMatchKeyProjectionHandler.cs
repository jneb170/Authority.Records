using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="NameMatchKeyReadModel"/> in step with the Master Name Index. Every event
/// rebuilds the name's primary keys from the Name as it is now, and writes nothing when they
/// already match, so a replayed or out-of-order event is harmless.
/// </summary>
public sealed class NameMatchKeyProjectionHandler :
    INotificationHandler<NameCreatedDomainEvent>,
    INotificationHandler<NameDetailsUpdatedDomainEvent>,
    INotificationHandler<NameSoftDeletedDomainEvent>,
    INotificationHandler<NameRestoredDomainEvent>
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

    private async Task RefreshAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var name = await _dbContext.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nameId, cancellationToken);

        var desired = name is null || name.IsDeleted
            ? []
            : NameMatchKeyReadModel.PrimaryKeysFor(name);

        var existing = await _dbContext.NameMatchKeyReadModels
            .Where(k => k.NameId == nameId && k.KeySource == NameMatchKeyReadModel.PrimaryKeySource)
            .ToListAsync(cancellationToken);

        if (SameKeys(existing, desired))
            return;

        _dbContext.NameMatchKeyReadModels.RemoveRange(existing);
        _dbContext.NameMatchKeyReadModels.AddRange(desired);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static bool SameKeys(IReadOnlyCollection<NameMatchKeyReadModel> a, IReadOnlyCollection<NameMatchKeyReadModel> b) =>
        a.Count == b.Count && a.Select(Signature).ToHashSet().SetEquals(b.Select(Signature));

    private static string Signature(NameMatchKeyReadModel k) =>
        string.Join('|', k.NameType, k.LastNameKey, k.LastNameSoundex, k.FirstNameKey, k.FirstNameSoundex,
            k.DateOfBirth?.ToString("yyyyMMdd"), k.DriversLicenseKey, k.DriversLicenseStateId, k.FbiNumberKey);
}
