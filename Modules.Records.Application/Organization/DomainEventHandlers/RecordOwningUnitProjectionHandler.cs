using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Organization.DomainEventHandlers;

/// <summary>
/// Copies a record's owning unit to its read model (roadmap 1.3), so unit scopes read it from there. It copies the
/// record's current unit, not the one the event names, so an event the outbox replays late (a failed A to B retried
/// after B to C) cannot put an old unit back. A missing read model is left for the rebuild, which copies it too.
/// </summary>
public sealed class RecordOwningUnitProjectionHandler(IApplicationDbContext db)
    : INotificationHandler<RecordOwningUnitChangedDomainEvent>
{
    public async Task Handle(RecordOwningUnitChangedDomainEvent notification, CancellationToken cancellationToken)
    {
        var id = notification.RecordId;
        switch (notification.RecordType)
        {
            case InvolvementOwnerTypes.Incident:
                var incidentUnit = await db.Incidents.AsNoTracking().IgnoreQueryFilters()
                    .Where(r => r.Id == id).Select(r => r.OwningUnitId).FirstOrDefaultAsync(cancellationToken);
                if (await db.IncidentReadModels.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } incident)
                    incident.ApplyOwningUnit(incidentUnit);
                break;
            case InvolvementOwnerTypes.Arrest:
                var arrestUnit = await db.Arrests.AsNoTracking().IgnoreQueryFilters()
                    .Where(r => r.Id == id).Select(r => r.OwningUnitId).FirstOrDefaultAsync(cancellationToken);
                if (await db.ArrestReadModels.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } arrest)
                    arrest.ApplyOwningUnit(arrestUnit);
                break;
            case InvolvementOwnerTypes.Citation:
                var citationUnit = await db.Citations.AsNoTracking().IgnoreQueryFilters()
                    .Where(r => r.Id == id).Select(r => r.OwningUnitId).FirstOrDefaultAsync(cancellationToken);
                if (await db.CitationReadModels.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == id, cancellationToken) is { } citation)
                    citation.ApplyOwningUnit(citationUnit);
                break;
            default:
                return;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
