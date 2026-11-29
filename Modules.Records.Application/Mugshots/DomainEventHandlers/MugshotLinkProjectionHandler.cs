using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Mugshots.DomainEventHandlers;

/// <summary>
/// Keeps the photo link rows, and the photo their owner's lists show. Both are written from what stands now, and an
/// event only says which link and which owner to look at: the link's row from the link
/// (<see cref="MugshotLinkReadModelSync"/>), and the owner's row from the owner and its links (the owner type's
/// read-model sync). A merge moves a photo to another name under the same link and raises an unlink naming the old
/// owner and a link naming the new one: each writes the one link row as the link stands, and its own owner's photo.
/// </summary>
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

    public Task Handle(MugshotLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.OwnerType, notification.OwnerId, cancellationToken);

    public Task Handle(MugshotOwnerPrimaryChangedDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.OwnerType, notification.OwnerId, cancellationToken);

    public Task Handle(MugshotUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
        => SyncAsync(notification.LinkId, notification.OwnerType, notification.OwnerId, cancellationToken);

    private async Task SyncAsync(Guid linkId, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        await MugshotLinkReadModelSync.SyncAsync(_dbContext, linkId, cancellationToken);
        // The owner's row, with the photo its lists show, whether or not the link's row needed writing.
        await (ownerType switch
        {
            MugshotOwnerTypes.Name => NameReadModelSync.SyncAsync(_dbContext, ownerId, cancellationToken),
            MugshotOwnerTypes.Arrest => ArrestReadModelSync.SyncAsync(_dbContext, ownerId, cancellationToken),
            _ => Task.CompletedTask,
        });
    }
}
