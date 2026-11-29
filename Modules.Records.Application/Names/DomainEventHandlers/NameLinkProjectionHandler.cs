using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.Involvements.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Follows a report's link to the Master Name Index when a merge, an unmerge or a relink moves it.
/// The row that holds the name is written from the record as it stands (its read-model sync), not from the event's
/// target, so an event replayed out of order (an outbox retry after a later unmerge) leaves the read model where the
/// record is. Filings and employer rows have no read model that holds the name.
/// </summary>
public sealed class NameLinkProjectionHandler : INotificationHandler<NameLinkMovedDomainEvent>
{
    private readonly IApplicationDbContext _dbContext;

    public NameLinkProjectionHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task Handle(NameLinkMovedDomainEvent notification, CancellationToken cancellationToken)
    {
        switch (notification.RecordType)
        {
            // The whole row, written from the record as it stands.
            case NameLinkRecordTypes.Arrest:
                await ArrestReadModelSync.SyncAsync(_dbContext, notification.RecordId, cancellationToken);
                return;

            case NameLinkRecordTypes.Citation:
                await CitationReadModelSync.SyncAsync(_dbContext, notification.RecordId, cancellationToken);
                return;

            case NameLinkRecordTypes.Involvement:
                await InvolvementReadModelSync.SyncAsync(_dbContext, MasterIndexTypes.Name, notification.RecordId, cancellationToken);
                return;

            default:
                return;
        }
    }
}
