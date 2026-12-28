using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// Keeps the report facts in step with the records, in the save (roadmap 1.21, D33). Every handler uses the event only to
/// find the record and calls <see cref="ReportFactBuilder"/>, which writes the record's rows from the record as it stands
/// now, so a late, repeated or out-of-order delivery converges on the current state.
/// <list type="bullet">
/// <item>An incident's own changes (its content notice, <c>RecordContentChangedDomainEvent</c>, which every change to its
/// row or its children raises, and the NIBRS administrative changes that do not move it) rebuild the incident and its
/// case.</item>
/// <item>An arrest's or a citation's changes rebuild it and every incident it is linked to (clearance, D7); a link made,
/// removed or changed rebuilds the incident on its side.</item>
/// <item>A case's events, its activity log among them, rebuild the case. So does a supplement (a narrative) linked to,
/// unlinked from, deleted from or restored to its incident: it is the case's last activity, as on the case list.</item>
/// <item>What can reach thousands of records is only queued for <c>ReportFactsWorker</c> (D34), so the save does not
/// wait for them: a name merge's moved arrests and citations, a charge of the catalog changed, a location corrected,
/// and a change to the agency's time zone, adult age or state.</item>
/// </list>
/// Every read is past the agency filter, in system mode, so the work is the same in a user's save as in the outbox's
/// delivery.
/// </summary>
public sealed class ReportFactsProjectionHandler(IApplicationDbContext db) :
    INotificationHandler<RecordContentChangedDomainEvent<Incident>>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Incident>>,
    INotificationHandler<IncidentVoidedDomainEvent>,
    INotificationHandler<IncidentSoftDeletedDomainEvent>,
    INotificationHandler<IncidentRestoredDomainEvent>,
    INotificationHandler<IncidentNibrsSegmentChangedDomainEvent>,
    INotificationHandler<IncidentFamilyViolenceUpdatedDomainEvent>,
    INotificationHandler<IncidentExceptionalClearanceChangedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<ArrestDetailsUpdatedDomainEvent>,
    INotificationHandler<CitationDetailsUpdatedDomainEvent>,
    INotificationHandler<IncidentChargeLinkedDomainEvent>,
    INotificationHandler<IncidentChargeUnlinkedDomainEvent>,
    INotificationHandler<IncidentAmendmentStartedDomainEvent>,
    INotificationHandler<IncidentAmendedDomainEvent>,
    INotificationHandler<IncidentReviewSubmittedDomainEvent>,
    INotificationHandler<IncidentReviewWithdrawnDomainEvent>,
    INotificationHandler<IncidentReviewApprovedDomainEvent>,
    INotificationHandler<IncidentReviewReturnedDomainEvent>,
    INotificationHandler<IncidentReopenRequestedDomainEvent>,
    INotificationHandler<IncidentReopenRequestDeclinedDomainEvent>,
    INotificationHandler<IncidentReopenRequestWithdrawnDomainEvent>,
    INotificationHandler<LockAcquiredDomainEvent<Incident>>,
    INotificationHandler<LockReleasedDomainEvent<Incident>>,
    INotificationHandler<LockOverriddenDomainEvent<Incident>>,
    INotificationHandler<LockAcquiredDomainEvent<Arrest>>,
    INotificationHandler<LockReleasedDomainEvent<Arrest>>,
    INotificationHandler<LockOverriddenDomainEvent<Arrest>>,
    INotificationHandler<LockAcquiredDomainEvent<Citation>>,
    INotificationHandler<LockReleasedDomainEvent<Citation>>,
    INotificationHandler<LockOverriddenDomainEvent<Citation>>,
    INotificationHandler<CitationCorrectedDomainEvent>,
    INotificationHandler<CitationCourtAppearanceChangedDomainEvent>,
    INotificationHandler<CaseClosureRequestedDomainEvent>,
    INotificationHandler<RecordContentChangedDomainEvent<Arrest>>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Arrest>>,
    INotificationHandler<ArrestSoftDeletedDomainEvent>,
    INotificationHandler<ArrestRestoredDomainEvent>,
    INotificationHandler<ArrestChargeLinkedDomainEvent>,
    INotificationHandler<ArrestChargeUnlinkedDomainEvent>,
    INotificationHandler<ArrestNibrsArresteeUpdatedDomainEvent>,
    INotificationHandler<ArrestLinkedToIncidentDomainEvent>,
    INotificationHandler<ArrestUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<IncidentArrestLinkReportingChangedDomainEvent>,
    INotificationHandler<PicklistItemUpdatedDomainEvent>,
    INotificationHandler<RecordContentChangedDomainEvent<Citation>>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Citation>>,
    INotificationHandler<CitationIssuedDomainEvent>,
    INotificationHandler<CitationSoftDeletedDomainEvent>,
    INotificationHandler<CitationRestoredDomainEvent>,
    INotificationHandler<CitationChargeLinkedDomainEvent>,
    INotificationHandler<CitationChargeUnlinkedDomainEvent>,
    INotificationHandler<CitationNibrsArresteeUpdatedDomainEvent>,
    INotificationHandler<CitationLinkedToIncidentDomainEvent>,
    INotificationHandler<CitationUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<IncidentCitationLinkReportingChangedDomainEvent>,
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
    INotificationHandler<CaseClosureRequestDecidedDomainEvent>,
    INotificationHandler<CaseFilingDraftedDomainEvent>,
    INotificationHandler<CaseFilingChangedDomainEvent>,
    INotificationHandler<CaseFilingDiscardedDomainEvent>,
    INotificationHandler<CaseFiledDomainEvent>,
    INotificationHandler<CaseFilingDecidedDomainEvent>,
    INotificationHandler<NarrativeLinkedToOwnerDomainEvent>,
    INotificationHandler<NarrativeUnlinkedFromOwnerDomainEvent>,
    INotificationHandler<NarrativeSoftDeletedDomainEvent>,
    INotificationHandler<NarrativeRestoredDomainEvent>,
    INotificationHandler<NameLinkMovedDomainEvent>,
    INotificationHandler<ChargeUpdatedDomainEvent>,
    INotificationHandler<ChargeNibrsMappingAppliedDomainEvent>,
    INotificationHandler<RecordContentChangedDomainEvent<Location>>,
    INotificationHandler<AgencyConfigurationSetDomainEvent>,
    INotificationHandler<AgencyConfigurationDeletedDomainEvent>
{
    /// <summary>The settings every fact row of an agency depends on (D33): a change queues the whole agency.</summary>
    public static readonly IReadOnlySet<string> SettingsEveryRowFollows = new HashSet<string>(StringComparer.Ordinal)
    {
        ConfigurationKeys.TimeZoneId,
        ConfigurationKeys.AdultCriminalAge,
        ConfigurationKeys.AgencyState,
    };

    // ---- Incidents ----

    public Task Handle(RecordContentChangedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LifecycleStatusChangedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.AggregateId, cancellationToken);

    public Task Handle(IncidentVoidedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentRestoredDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentNibrsSegmentChangedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // The family violence section's answer is what the figures count by (post-MVP item 7).
    public Task Handle(IncidentFamilyViolenceUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // DE 4 and DE 5 are saved apart from the incident's content, so they raise no content notice.
    public Task Handle(IncidentExceptionalClearanceChangedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // Raised by the incident in saves that may not move its content version, yet move its event counter, which the rows
    // keep as their revision: rebuilt, so the refresh does not find the rows behind the record (D34).
    // A page save calls UpdateDetails whether or not anything changed: with nothing changed there is no content notice,
    // but the counter moves.
    public Task Handle(IncidentDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    public Task Handle(ArrestDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(CitationDetailsUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(IncidentChargeLinkedDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    public Task Handle(IncidentChargeUnlinkedDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    public Task Handle(IncidentAmendmentStartedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentAmendedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewSubmittedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewWithdrawnDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewApprovedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReviewReturnedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // A request to reopen the closed report (1.1 PR 8) changes nothing a row says, but it moves the incident's event
    // counter, as a lock step does: only the incident's own rows are written again, with the revision. An approval comes
    // with the reopen's status change, which rebuilds it.
    public Task Handle(IncidentReopenRequestedDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReopenRequestDeclinedDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    public Task Handle(IncidentReopenRequestWithdrawnDomainEvent notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.IncidentId, cancellationToken);

    // A lock step changes nothing a row says, but it moves the record's event counter: only the record's own rows are
    // written again, with the revision.
    public Task Handle(LockAcquiredDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Incident> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildIncidentAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildArrestAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildArrestAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildArrestAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockAcquiredDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildCitationAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockReleasedDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildCitationAsync(db, notification.AggregateId, cancellationToken);

    public Task Handle(LockOverriddenDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildCitationAsync(db, notification.AggregateId, cancellationToken);

    // ---- Arrests ----

    public Task Handle(RecordContentChangedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LifecycleStatusChangedDomainEvent<Arrest> notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.AggregateId, cancellationToken);

    public Task Handle(ArrestSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestRestoredDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestChargeLinkedDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestChargeUnlinkedDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestNibrsArresteeUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => ArrestAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(ArrestUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentArrestLinkReportingChangedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // ---- Citations ----

    public Task Handle(RecordContentChangedDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => CitationAsync(notification.AggregateId, cancellationToken);

    public Task Handle(LifecycleStatusChangedDomainEvent<Citation> notification, CancellationToken cancellationToken)
        => CitationAsync(notification.AggregateId, cancellationToken);

    public Task Handle(CitationIssuedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationRestoredDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationChargeLinkedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationChargeUnlinkedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationCorrectedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationCourtAppearanceChangedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationNibrsArresteeUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => CitationAsync(notification.CitationId, cancellationToken);

    public Task Handle(CitationLinkedToIncidentDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(CitationUnlinkedFromIncidentDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    public Task Handle(IncidentCitationLinkReportingChangedDomainEvent notification, CancellationToken cancellationToken)
        => IncidentAsync(notification.IncidentId, cancellationToken);

    // ---- Cases ----

    public Task Handle(CaseOpenedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseAssignedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseUnassignedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseStatusChangedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseActivityLoggedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseActivityStruckDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseTaskAssignedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseTaskChangedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseTaskCompletedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseTaskCancelledDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseSolvabilityAssessedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseScreenedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseClosureRequestedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseClosureRequestDecidedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseFilingDraftedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseFilingChangedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseFilingDiscardedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseFiledDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);
    public Task Handle(CaseFilingDecidedDomainEvent notification, CancellationToken cancellationToken) => CaseAsync(notification.CaseId, cancellationToken);

    // A supplement written on the incident since the case opened is the case's last activity (CaseActivityClock), and
    // none of these moves the case itself, so the refresh would never find the row behind.
    public Task Handle(NarrativeLinkedToOwnerDomainEvent notification, CancellationToken cancellationToken)
        => notification.OwnerType == NarrativeOwnerTypes.Incident ? IncidentCaseAsync(notification.OwnerId, cancellationToken) : Task.CompletedTask;

    public Task Handle(NarrativeUnlinkedFromOwnerDomainEvent notification, CancellationToken cancellationToken)
        => notification.OwnerType == NarrativeOwnerTypes.Incident ? IncidentCaseAsync(notification.OwnerId, cancellationToken) : Task.CompletedTask;

    public Task Handle(NarrativeSoftDeletedDomainEvent notification, CancellationToken cancellationToken)
        => NarrativeCasesAsync(notification.NarrativeId, cancellationToken);

    public Task Handle(NarrativeRestoredDomainEvent notification, CancellationToken cancellationToken)
        => NarrativeCasesAsync(notification.NarrativeId, cancellationToken);

    // ---- Queued for the worker (D33, D34) ----

    // A merge, an unmerge or a relink moves an arrest's or a citation's person, the facts' distinct arrestee.
    public async Task Handle(NameLinkMovedDomainEvent notification, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        // A victim or offender relinked is raised by its incident, whose event counter moves: its rows are rebuilt.
        if (notification.RecordType is NameLinkRecordTypes.IncidentVictim or NameLinkRecordTypes.IncidentOffender)
        {
            await IncidentAsync(notification.AggregateId, cancellationToken);
            return;
        }
        var record = notification.RecordType switch
        {
            NameLinkRecordTypes.Arrest => await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .Where(a => a.Id == notification.RecordId)
                .Select(a => new { a.JurisdictionId, a.AgencyId, Type = ReportFactRecordTypes.Arrest })
                .FirstOrDefaultAsync(cancellationToken),
            NameLinkRecordTypes.Citation => await db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .Where(c => c.Id == notification.RecordId)
                .Select(c => new { c.JurisdictionId, c.AgencyId, Type = ReportFactRecordTypes.Citation })
                .FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (record is not null)
            await QueueAsync(record.JurisdictionId, record.AgencyId, record.Type, notification.RecordId, cancellationToken);
    }

    public Task Handle(ChargeUpdatedDomainEvent notification, CancellationToken cancellationToken)
        => QueueChargeAsync(notification.ChargeId, cancellationToken);

    public Task Handle(ChargeNibrsMappingAppliedDomainEvent notification, CancellationToken cancellationToken)
        => QueueChargeAsync(notification.ChargeId, cancellationToken);

    public async Task Handle(RecordContentChangedDomainEvent<Location> notification, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var jurisdictionId = await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => l.Id == notification.AggregateId)
            .Select(l => (Guid?)l.JurisdictionId)
            .FirstOrDefaultAsync(cancellationToken);
        // A new location is on no record yet: nothing to queue.
        if (jurisdictionId is { } jurisdiction && await LocationIsUsedAsync(notification.AggregateId, cancellationToken))
            await QueueAsync(jurisdiction, Guid.Empty, ReportFactRecordTypes.Location, notification.AggregateId, cancellationToken);
    }

    /// <summary>
    /// A street direction or street type relabelled (spec Review, PR 3, item 12): the hundred block prints them by their
    /// labels (D42), so every location using the item is queued, and the worker rebuilds the records at each. Only the
    /// label matters; an order change or a new item moves no row. A location on no record expands to nothing.
    /// </summary>
    public async Task Handle(PicklistItemUpdatedDomainEvent notification, CancellationToken cancellationToken)
    {
        if (notification.PreviousLabel is null || string.Equals(notification.PreviousLabel, notification.Label, StringComparison.Ordinal)
            || notification.PicklistType is not (PicklistTypes.Direction or PicklistTypes.StreetType))
            return;
        using var system = SystemAccess.Begin();
        var itemId = notification.PicklistItemId;
        // Only a location some record stands at, as LocationIsUsedAsync asks of one location: an unused one has no facts.
        var incidents = db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var arrests = db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var citations = db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var locations = await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => l.PreDirectionId == itemId || l.StreetTypeId == itemId || l.PostDirectionId == itemId
                // An intersection prints its cross street too (roadmap 1.12).
                || l.CrossPreDirectionId == itemId || l.CrossStreetTypeId == itemId || l.CrossPostDirectionId == itemId)
            .Where(l => incidents.Any(i => i.LocationId == l.Id) || arrests.Any(a => a.LocationId == l.Id) || citations.Any(c => c.LocationId == l.Id))
            .Select(l => new { l.Id, l.JurisdictionId })
            .ToListAsync(cancellationToken);
        if (locations.Count == 0)
            return;
        var now = DateTime.UtcNow;
        foreach (var location in locations)
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(location.JurisdictionId, Guid.Empty, ReportFactRecordTypes.Location, location.Id, now));
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task Handle(AgencyConfigurationSetDomainEvent notification, CancellationToken cancellationToken)
        => SettingAsync(notification.JurisdictionId, notification.AgencyId, notification.Key, notification.Value, notification.PreviousValue, cancellationToken);

    public Task Handle(AgencyConfigurationDeletedDomainEvent notification, CancellationToken cancellationToken)
        => SettingAsync(notification.JurisdictionId, notification.AgencyId, notification.Key, null, notification.PreviousValue, cancellationToken);

    private async Task SettingAsync(Guid jurisdictionId, Guid agencyId, string key, string? value, string? previous, CancellationToken cancellationToken)
    {
        if (!SettingsEveryRowFollows.Contains(key) || string.Equals(value, previous, StringComparison.Ordinal))
            return;
        using var system = SystemAccess.Begin();
        // An agency whose facts were never filled has nothing to redo: its first fill reads the setting as it is then.
        if (!await db.ReportFactsStates.IgnoreQueryFilters([QueryFilterNames.Agency]).AnyAsync(s => s.AgencyId == agencyId, cancellationToken))
            return;
        await QueueAsync(jurisdictionId, agencyId, ReportFactRecordTypes.Agency, agencyId, cancellationToken);
    }

    private async Task QueueChargeAsync(Guid chargeId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var jurisdictionId = await db.Charges.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(c => c.Id == chargeId)
            .Select(c => (Guid?)c.JurisdictionId)
            .FirstOrDefaultAsync(cancellationToken);
        if (jurisdictionId is not { } jurisdiction)
            return;
        // A charge no record holds yet changes no fact.
        var used = await db.ArrestChargeLinks.AnyAsync(l => l.ChargeId == chargeId, cancellationToken)
                   || await db.CitationChargeLinks.AnyAsync(l => l.ChargeId == chargeId, cancellationToken);
        if (used)
            await QueueAsync(jurisdiction, Guid.Empty, ReportFactRecordTypes.Charge, chargeId, cancellationToken);
    }

    private async Task<bool> LocationIsUsedAsync(Guid locationId, CancellationToken cancellationToken) =>
        await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AnyAsync(i => i.LocationId == locationId, cancellationToken)
        || await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AnyAsync(a => a.LocationId == locationId, cancellationToken)
        || await db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AnyAsync(c => c.LocationId == locationId, cancellationToken);

    private async Task QueueAsync(Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        db.ReportFactsQueue.Add(new ReportFactsQueueEntry(jurisdictionId, agencyId, recordType, recordId, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
    }

    // ---- Builds ----

    private async Task IncidentAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        await ReportFactBuilder.BuildIncidentAsync(db, incidentId, cancellationToken);
        // The case counts only while its incident is reportable (D2): a void, a delete or a restore moves it.
        await IncidentCaseAsync(incidentId, cancellationToken);
    }

    private async Task IncidentCaseAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var caseId = await db.Cases.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(c => c.IncidentId == incidentId)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (caseId is { } id)
            await ReportFactBuilder.BuildCaseAsync(db, id, cancellationToken);
    }

    private async Task NarrativeCasesAsync(Guid narrativeId, CancellationToken cancellationToken)
    {
        var incidentIds = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId && l.OwnerType == NarrativeOwnerTypes.Incident)
            .Select(l => l.OwnerId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var incidentId in incidentIds)
            await IncidentCaseAsync(incidentId, cancellationToken);
    }

    private async Task ArrestAsync(Guid arrestId, CancellationToken cancellationToken)
    {
        await ReportFactBuilder.BuildArrestAsync(db, arrestId, cancellationToken);
        var incidentIds = await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).Distinct().ToListAsync(cancellationToken);
        foreach (var incidentId in incidentIds)
            await ReportFactBuilder.BuildIncidentAsync(db, incidentId, cancellationToken);
    }

    private async Task CitationAsync(Guid citationId, CancellationToken cancellationToken)
    {
        await ReportFactBuilder.BuildCitationAsync(db, citationId, cancellationToken);
        var incidentIds = await db.IncidentCitationLinks.Where(l => l.CitationId == citationId).Select(l => l.IncidentId).Distinct().ToListAsync(cancellationToken);
        foreach (var incidentId in incidentIds)
            await ReportFactBuilder.BuildIncidentAsync(db, incidentId, cancellationToken);
    }

    private Task CaseAsync(Guid caseId, CancellationToken cancellationToken)
        => ReportFactBuilder.BuildCaseAsync(db, caseId, cancellationToken);
}
