using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Mugshots.DomainEventHandlers;

public sealed class MugshotLinkProjectionHandler :
    INotificationHandler<MugshotLinkedToOwnerDomainEvent>,
    INotificationHandler<MugshotOwnerPrimaryChangedDomainEvent>,
    INotificationHandler<MugshotUnlinkedFromOwnerDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public MugshotLinkProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task Handle(MugshotLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
    {
        var exists = await _dbContext.MugshotLinkReadModels
            .AnyAsync(l => l.Id == notification.LinkId, cancellationToken);

        if (!exists)
        {
            _dbContext.MugshotLinkReadModels.Add(MugshotLinkReadModel.Create(
                notification.LinkId,
                notification.JurisdictionId,
                notification.MugshotId,
                notification.OwnerType,
                notification.OwnerId,
                notification.IsPrimary,
                notification.DisplayOrder,
                notification.OccurredOnUtc));

            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        await UpdateOwnerPreviewAsync(notification.OwnerType, notification.OwnerId, cancellationToken);
    }

    public async Task Handle(MugshotOwnerPrimaryChangedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.MugshotLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);

        if (readModel is null)
        {
            return;
        }

        readModel.ApplyPrimaryChanged(notification.IsPrimary);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await UpdateOwnerPreviewAsync(notification.OwnerType, notification.OwnerId, cancellationToken);
    }

    public async Task Handle(MugshotUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await _dbContext.MugshotLinkReadModels
            .FirstOrDefaultAsync(l => l.Id == notification.LinkId, cancellationToken);

        if (readModel is not null)
        {
            _dbContext.MugshotLinkReadModels.Remove(readModel);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        await UpdateOwnerPreviewAsync(notification.OwnerType, notification.OwnerId, cancellationToken);
    }

    /// <summary>
    /// The owner's row, with the photo its lists show, written from the owner and its links as they stand (the
    /// owner type's read-model sync), so a link event delivered again, late or out of order cannot show an old photo.
    /// </summary>
    private Task UpdateOwnerPreviewAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken) => ownerType switch
    {
        MugshotOwnerTypes.Name => NameReadModelSync.SyncAsync(_dbContext, ownerId, cancellationToken),
        MugshotOwnerTypes.Arrest => ArrestReadModelSync.SyncAsync(_dbContext, ownerId, cancellationToken),
        _ => Task.CompletedTask,
    };
}
