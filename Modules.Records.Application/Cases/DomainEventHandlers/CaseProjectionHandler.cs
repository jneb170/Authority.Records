using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Cases.DomainEventHandlers;

/// <summary>
/// Keeps <see cref="CaseReadModel"/> in step with the <see cref="Domain.Entities.Case"/> aggregate,
/// its activity log, its tasks, its incident and the supplements on it. Every event re-projects the whole row
/// from the source tables (<see cref="CaseReadModelSync"/>), so replaying events (outbox retry, double dispatch) or
/// receiving them out of order always converges on the current state.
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
    INotificationHandler<CaseFilingDraftedDomainEvent>,
    INotificationHandler<CaseFilingChangedDomainEvent>,
    INotificationHandler<CaseFilingDiscardedDomainEvent>,
    INotificationHandler<CaseFiledDomainEvent>,
    INotificationHandler<CaseFilingDecidedDomainEvent>,
    INotificationHandler<ArrestLinkedToIncidentDomainEvent>,
    INotificationHandler<ArrestUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<ArrestDetailsUpdatedDomainEvent>,
    INotificationHandler<ArrestSoftDeletedDomainEvent>,
    INotificationHandler<ArrestRestoredDomainEvent>,
    INotificationHandler<NameLinkMovedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<IncidentNumberCorrectedDomainEvent>,
    INotificationHandler<IncidentSoftDeletedDomainEvent>,
    INotificationHandler<IncidentRestoredDomainEvent>,
    INotificationHandler<IncidentVoidedDomainEvent>,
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

    public Task Handle(CaseFilingDraftedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseFilingChangedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseFilingDiscardedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseFiledDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    public Task Handle(CaseFilingDecidedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectAsync(notification.CaseId, cancellationToken);

    // An arrest linked to the incident with no filing puts the case in "To file".
    public Task Handle(ArrestLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    public Task Handle(ArrestUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    // The arrest's person or time moves which arrests a filing covers and the custody clock.
    public Task Handle(ArrestDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectArrestCasesAsync(notification.ArrestId, cancellationToken);

    // A deleted arrest no longer needs filing; a restored one does again.
    public Task Handle(ArrestSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectArrestCasesAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestRestoredDomainEvent notification, CancellationToken cancellationToken)
        => ProjectArrestCasesAsync(notification.ArrestId, cancellationToken);

    // A merge, an unmerge or a relink moves an arrest's person or a filing's defendant with no other event of the
    // arrest or the filing, and a filing covers the arrests of its defendant: which arrests still need filing moves.
    public async Task Handle(NameLinkMovedDomainEvent notification, CancellationToken cancellationToken)
    {
        switch (notification.RecordType)
        {
            case NameLinkRecordTypes.Arrest:
                await ProjectArrestCasesAsync(notification.RecordId, cancellationToken);
                return;

            case NameLinkRecordTypes.CaseFiling:
                // Every agency's, as for the incident's case below: a merge moves the filings of every agency.
                var caseId = await db.CaseFilings.AsNoTracking()
                    .IgnoreQueryFilters([QueryFilterNames.Agency])
                    .Where(f => f.Id == notification.RecordId)
                    .Select(f => (Guid?)f.CaseId)
                    .FirstOrDefaultAsync(cancellationToken);
                if (caseId is { } id)
                    await ProjectAsync(id, cancellationToken);
                return;

            default:
                return;
        }
    }

    private async Task ProjectArrestCasesAsync(Guid arrestId, CancellationToken cancellationToken)
    {
        var incidentIds = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => l.ArrestId == arrestId)
            .Select(l => l.IncidentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var incidentId in incidentIds)
            await ProjectIncidentCaseAsync(incidentId, cancellationToken);
    }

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

    // The incident number and summary shown in every queue follow the report, and a deleted or
    // voided report takes its case out of the queues. The row is re-projected from the incident
    // aggregate, so it does not matter whether the incident read model has been updated yet.
    public Task Handle(IncidentDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    // The case row shows its incident's number.
    public Task Handle(IncidentNumberCorrectedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentRestoredDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentVoidedDomainEvent notification, CancellationToken cancellationToken)
        => ProjectIncidentCaseAsync(notification.IncidentId, cancellationToken);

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
        // Every agency's: the event may have been raised by another agency's save (an arrest of theirs linked to
        // this incident), and the case's row follows it all the same.
        var caseId = await db.Cases.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(c => c.IncidentId == incidentId)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (caseId is { } id)
            await ProjectAsync(id, cancellationToken);
    }

    private Task ProjectAsync(Guid caseId, CancellationToken cancellationToken)
        => CaseReadModelSync.SyncAsync(db, caseId, cancellationToken);
}
