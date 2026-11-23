using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Names.DomainEventHandlers;

/// <summary>
/// Follows a report's link to the Master Name Index when a merge, an unmerge or a relink moves it.
/// It copies the link the record holds now, not the event's target, so an event replayed out of
/// order (an outbox retry after a later unmerge) leaves the read model where the record is.
/// Filings and employer rows have no read model that holds the name.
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
                var arrestName = await _dbContext.Arrests
                    .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                    .AsNoTracking()
                    .Where(a => a.Id == notification.RecordId)
                    .Select(a => new { a.NameId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (arrestName is null || arrest.NameId == arrestName.NameId)
                    return;
                arrest.ApplyNameLink(arrestName.NameId);
                break;

            case NameLinkRecordTypes.Citation:
                var citation = await _dbContext.CitationReadModels.FirstOrDefaultAsync(c => c.Id == notification.RecordId, cancellationToken);
                if (citation is null)
                    return;
                var defendant = await _dbContext.Citations
                    .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                    .AsNoTracking()
                    .Where(c => c.Id == notification.RecordId)
                    .Select(c => new { c.DefendantNameId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (defendant is null || citation.DefendantNameId == defendant.DefendantNameId)
                    return;
                citation.ApplyDefendantLink(defendant.DefendantNameId);
                break;

            case NameLinkRecordTypes.Involvement:
                var involvement = await _dbContext.InvolvementReadModels.FirstOrDefaultAsync(i => i.Id == notification.RecordId, cancellationToken);
                if (involvement is null)
                    return;
                // An unlinked involvement has no read model; its unlink event removed it.
                var current = await _dbContext.NameInvolvements
                    .IgnoreQueryFilters([QueryFilterNames.Agency])
                    .AsNoTracking()
                    .Where(i => i.Id == notification.RecordId)
                    .Select(i => (Guid?)i.NameId)
                    .FirstOrDefaultAsync(cancellationToken);
                if (current is not { } nameId || involvement.IndexEntryId == nameId)
                    return;
                involvement.ApplyIndexEntryMoved(nameId);
                break;

            default:
                return;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
