using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Cases.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="CaseReadModel"/> in step with the <see cref="Domain.Entities.Case"/> aggregate.
/// Every case event re-projects the whole row from the aggregate, so replaying events (outbox
/// retry, double dispatch) or receiving them out of order always converges on the current state.
/// </summary>
public sealed class CaseProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<CaseOpenedDomainEvent>,
    INotificationHandler<CaseAssignedDomainEvent>,
    INotificationHandler<CaseUnassignedDomainEvent>,
    INotificationHandler<CaseStatusChangedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>
{
    public Task Handle(CaseOpenedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseAssignedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseUnassignedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseStatusChangedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    /// <summary>The incident number and summary shown in every queue follow the report.</summary>
    public async Task Handle(IncidentDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
    {
        var readModel = await db.CaseReadModels
            .FirstOrDefaultAsync(c => c.IncidentId == notification.IncidentId, cancellationToken);
        if (readModel is null)
            return;

        var incident = await db.IncidentReadModels.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == notification.IncidentId, cancellationToken);
        if (incident is null)
            return;

        readModel.ApplyIncident(incident);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task ProjectAsync(Guid caseId, CancellationToken cancellationToken)
    {
        // Background dispatch (outbox) runs with no signed-in user and is jurisdiction-wide;
        // a user's dispatch is limited to their agency, which owns the case it just changed.
        var source = await db.Cases.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (source is null)
            return;

        var incident = await db.IncidentReadModels.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == source.IncidentId, cancellationToken);

        var readModel = await db.CaseReadModels.FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (readModel is null)
            db.CaseReadModels.Add(CaseReadModel.From(source, incident));
        else
            readModel.Apply(source, incident);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (readModel is null)
        {
            // A concurrent dispatch inserted the row first; it projected the same aggregate state.
        }
    }
}
