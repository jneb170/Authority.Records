using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Follows a report's link to the Master Name Index when a merge, an unmerge or a relink moves it.
/// Sets the read model to the event's target, so a replay leaves it where it is. Filings and
/// employer rows have no read model that holds the name.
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
            case NameLinkRecordTypes.Arrest:
                var arrest = await _dbContext.ArrestReadModels.FirstOrDefaultAsync(a => a.Id == notification.RecordId, cancellationToken);
                if (arrest is null)
                    return;
                arrest.ApplyNameLink(notification.ToNameId);
                break;

            case NameLinkRecordTypes.Citation:
                var citation = await _dbContext.CitationReadModels.FirstOrDefaultAsync(c => c.Id == notification.RecordId, cancellationToken);
                if (citation is null)
                    return;
                citation.ApplyDefendantLink(notification.ToNameId);
                break;

            case NameLinkRecordTypes.Involvement:
                var involvement = await _dbContext.InvolvementReadModels.FirstOrDefaultAsync(i => i.Id == notification.RecordId, cancellationToken);
                if (involvement is null)
                    return;
                involvement.ApplyIndexEntryMoved(notification.ToNameId);
                break;

            default:
                return;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
