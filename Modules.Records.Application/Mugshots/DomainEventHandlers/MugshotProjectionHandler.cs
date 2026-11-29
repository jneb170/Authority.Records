using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Mugshots.DomainEventHandlers;

/// <summary>
/// Keeps the photo rows. An event only names the photo: its row is written from the photo as it stands
/// (<see cref="MugshotReadModelSync"/>), so the outbox delivering an event again, late or out of order can neither
/// bring back a deleted photo nor remove a restored one.
/// </summary>
public sealed class MugshotProjectionHandler :
    INotificationHandler<MugshotCreatedDomainEvent>,
    INotificationHandler<MugshotSoftDeletedDomainEvent>,
    INotificationHandler<MugshotRestoredDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public MugshotProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task Handle(MugshotCreatedDomainEvent notification, CancellationToken cancellationToken)
        => MugshotReadModelSync.SyncAsync(_dbContext, notification.MugshotId, cancellationToken);

    public Task Handle(MugshotSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => MugshotReadModelSync.SyncAsync(_dbContext, notification.MugshotId, cancellationToken);

    public Task Handle(MugshotRestoredDomainEvent notification, CancellationToken cancellationToken)
        => MugshotReadModelSync.SyncAsync(_dbContext, notification.MugshotId, cancellationToken);
}
