using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.FieldContacts.DomainEventHandlers;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Organization.DomainEventHandlers;

/// <summary>
/// Copies a record's owning unit to its read model (roadmap 1.3), so unit scopes read it from there. The record's row
/// is written from the record as it stands (its type's read-model sync), not from the unit the event names, so an
/// event the outbox replays late (a failed A to B retried after B to C) cannot put an old unit back.
/// </summary>
public sealed class RecordOwningUnitProjectionHandler(IApplicationDbContext db)
    : INotificationHandler<RecordOwningUnitChangedDomainEvent>
{
    public Task Handle(RecordOwningUnitChangedDomainEvent notification, CancellationToken cancellationToken)
        => notification.RecordType switch
        {
            InvolvementOwnerTypes.Incident => IncidentReadModelSync.SyncAsync(db, notification.RecordId, cancellationToken),
            InvolvementOwnerTypes.Arrest => ArrestReadModelSync.SyncAsync(db, notification.RecordId, cancellationToken),
            InvolvementOwnerTypes.Citation => CitationReadModelSync.SyncAsync(db, notification.RecordId, cancellationToken),
            FieldContact.RecordType => FieldContactReadModelSync.SyncAsync(db, notification.RecordId, cancellationToken),
            _ => Task.CompletedTask,
        };
}
