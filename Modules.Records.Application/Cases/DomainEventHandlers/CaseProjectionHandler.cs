using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Cases.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="CaseReadModel"/> in step with the <see cref="Domain.Entities.Case"/> aggregate,
/// its activity log, its tasks and the supplements on its incident. Every event re-projects the whole row
/// from the source tables, so replaying events (outbox retry, double dispatch) or receiving them
/// out of order always converges on the current state.
/// </summary>
public sealed class CaseProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<CaseOpenedDomainEvent>,
    INotificationHandler<CaseAssignedDomainEvent>,
    INotificationHandler<CaseUnassignedDomainEvent>,
    INotificationHandler<CaseStatusChangedDomainEvent>,
    INotificationHandler<CaseActivityLoggedDomainEvent>,
    INotificationHandler<CaseActivityStruckDomainEvent>,
    INotificationHandler<CaseTaskAssignedDomainEvent>,
    INotificationHandler<CaseTaskChangedDomainEvent>,
    INotificationHandler<CaseTaskCompletedDomainEvent>,
    INotificationHandler<CaseTaskCancelledDomainEvent>,
    INotificationHandler<CaseSolvabilityAssessedDomainEvent>,
    INotificationHandler<CaseScreenedDomainEvent>,
    INotificationHandler<CaseClosureRequestedDomainEvent>,
    INotificationHandler<CaseClosureRequestDecidedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<NarrativeLinkedToOwnerDomainEvent>,
    INotificationHandler<NarrativeUnlinkedFromOwnerDomainEvent>,
    INotificationHandler<NarrativeSoftDeletedDomainEvent>,
    INotificationHandler<NarrativeRestoredDomainEvent>
{
    public Task Handle(CaseOpenedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseAssignedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseUnassignedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseStatusChangedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseActivityLoggedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseActivityStruckDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseTaskAssignedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseTaskChangedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseTaskCompletedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseTaskCancelledDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseSolvabilityAssessedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseScreenedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseClosureRequestedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseClosureRequestDecidedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    // A supplement written, removed or restored on the incident moves the case's last activity.
    public Task Handle(NarrativeLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
        => notification.OwnerType == NarrativeOwnerTypes.Incident
            ? ProjectIncidentCaseAsync(notification.OwnerId, cancellationToken)
            : Task.CompletedTask;

    public Task Handle(NarrativeUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
        => notification.OwnerType == NarrativeOwnerTypes.Incident
            ? ProjectIncidentCaseAsync(notification.OwnerId, cancellationToken)
            : Task.CompletedTask;

    public Task Handle(NarrativeSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectNarrativeCasesAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeRestoredDomainEvent notification, CancellationToken cancellationToken)
        => ProjectNarrativeCasesAsync(notification.NarrativeId, cancellationToken);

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

    private async Task ProjectNarrativeCasesAsync(Guid narrativeId, CancellationToken cancellationToken)
    {
        var incidentIds = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId && l.OwnerType == NarrativeOwnerTypes.Incident)
            .Select(l => l.OwnerId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var incidentId in incidentIds)
            await ProjectIncidentCaseAsync(incidentId, cancellationToken);
    }

    private async Task ProjectIncidentCaseAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var caseId = await db.Cases.AsNoTracking()
            .Where(c => c.IncidentId == incidentId)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (caseId is { } id)
            await ProjectAsync(id, cancellationToken);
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
        var progress = await CaseActivityClock.ReadAsync(db, source, cancellationToken);

        var readModel = await db.CaseReadModels.FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (readModel is null)
            db.CaseReadModels.Add(CaseReadModel.From(source, incident, progress));
        else
            readModel.Apply(source, incident, progress);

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
