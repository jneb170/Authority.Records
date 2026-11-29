using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// Marks an accepted NIBRS report for resubmission (roadmap 1.2, specification section 5): for every domain event that
/// can change a projection, it finds the reports the event can affect that the state accepted (those with a
/// <see cref="NibrsReportState"/> row), rebuilds each one's projection and applies the result
/// (<see cref="NibrsReportState.ApplyCurrent"/>). The reports an arrest's or citation's event affects are the Group B
/// report of its apprehension and every incident any record of the apprehension is linked to, since DE 40 and DE 44
/// can change on all of them; an incident's event affects its own report and, through its linked records, the same.
/// </summary>
/// <remarks>
/// <para>Idempotent: it compares fingerprints and never counts events, so a second delivery by the outbox processor,
/// a replay or a rebuild leaves the same result.</para>
/// <para>Agency-pinned: an event is delivered in the request (whose query filters are the user's agency), or by the
/// outbox processor, which runs with no signed-in user and so with jurisdiction-wide filters. Names are shared across
/// the jurisdiction, so an unpinned read would group another agency's arrest of the same person into this agency's
/// apprehension. So the tracker takes each record the event names to its own agency (read ignoring only the
/// soft-delete filter, so a deleted record is placed too) and does all of that agency's work with every record, link
/// and report row read inside that agency (<see cref="AgencyNibrsSettings.AgencyId"/>), whichever way the event
/// arrives.</para>
/// <para>Another agency's share is the outbox's: a save marks the events its own delivery finished, and the processor
/// does not deliver those again. In a request the agency filter hides another agency's records and report rows, so
/// when an event names a record the request cannot place (a merge that moves the person of another agency's arrest;
/// another agency's arrest linked to this agency's incident), the tracker leaves the event to the outbox
/// (<see cref="DomainEventDelivery.LeaveToOutbox"/>), and the processor's delivery does that agency's share. No
/// filter is set aside for it, and no row of one agency is read or written for another.</para>
/// <para>A deleted record still names its neighbours: a deleted incident's links are read by its id, so the records
/// linked to it are re-checked (an apprehension that was its arrestee is a Group B report again), and a deleted arrest's
/// or citation's same-day records of the same person are re-checked (they form an apprehension of their own). It
/// writes only report rows, never a record. Reading a record's NIBRS view recomputes its status as well, so an event
/// missed here cannot show a wrong state there.</para>
/// </remarks>
public sealed class NibrsReportTracker(IApplicationDbContext db, ITenantProvider tenant) :
    // Incident: segments (offense, victim, offender, cargo theft, Texas), details, clearance, lifecycle, reopen,
    // void, delete and restore, and a victim's or offender's name link moving (Segment 9 reads the offender's person).
    INotificationHandler<IncidentNibrsSegmentChangedDomainEvent>,
    INotificationHandler<IncidentDetailsUpdatedDomainEvent>,
    INotificationHandler<IncidentExceptionalClearanceChangedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Incident>>,
    INotificationHandler<IncidentReopenedDomainEvent>,
    INotificationHandler<IncidentVoidedDomainEvent>,
    INotificationHandler<IncidentSoftDeletedDomainEvent>,
    INotificationHandler<IncidentRestoredDomainEvent>,
    // Arrest and citation: details, NIBRS arrestee fields, lifecycle, issue, charges, delete and restore, name links.
    INotificationHandler<ArrestDetailsUpdatedDomainEvent>,
    INotificationHandler<ArrestNibrsArresteeUpdatedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Arrest>>,
    INotificationHandler<ArrestChargeLinkedDomainEvent>,
    INotificationHandler<ArrestChargeUnlinkedDomainEvent>,
    INotificationHandler<ArrestSoftDeletedDomainEvent>,
    INotificationHandler<ArrestRestoredDomainEvent>,
    INotificationHandler<CitationDetailsUpdatedDomainEvent>,
    INotificationHandler<CitationNibrsArresteeUpdatedDomainEvent>,
    INotificationHandler<LifecycleStatusChangedDomainEvent<Citation>>,
    INotificationHandler<CitationIssuedDomainEvent>,
    INotificationHandler<CitationChargeLinkedDomainEvent>,
    INotificationHandler<CitationChargeUnlinkedDomainEvent>,
    INotificationHandler<CitationSoftDeletedDomainEvent>,
    INotificationHandler<CitationRestoredDomainEvent>,
    INotificationHandler<NameLinkMovedDomainEvent>,
    // Links: linked, unlinked, and the "report as arrestee" flag.
    INotificationHandler<ArrestLinkedToIncidentDomainEvent>,
    INotificationHandler<ArrestUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<CitationLinkedToIncidentDomainEvent>,
    INotificationHandler<CitationUnlinkedFromIncidentDomainEvent>,
    INotificationHandler<IncidentArrestLinkReportingChangedDomainEvent>,
    INotificationHandler<IncidentCitationLinkReportingChangedDomainEvent>
{
    public Task Handle(IncidentNibrsSegmentChangedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(IncidentDetailsUpdatedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(IncidentExceptionalClearanceChangedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(LifecycleStatusChangedDomainEvent<Incident> e, CancellationToken ct) => TrackAsync(incidents: [e.AggregateId], ct: ct);
    public Task Handle(IncidentReopenedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(IncidentVoidedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(IncidentSoftDeletedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);
    public Task Handle(IncidentRestoredDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], ct: ct);

    public Task Handle(ArrestDetailsUpdatedDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);
    public Task Handle(ArrestNibrsArresteeUpdatedDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);
    public Task Handle(LifecycleStatusChangedDomainEvent<Arrest> e, CancellationToken ct) => TrackAsync(arrests: [e.AggregateId], ct: ct);
    public Task Handle(ArrestChargeLinkedDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);
    public Task Handle(ArrestChargeUnlinkedDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);
    public Task Handle(ArrestSoftDeletedDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);
    public Task Handle(ArrestRestoredDomainEvent e, CancellationToken ct) => TrackAsync(arrests: [e.ArrestId], ct: ct);

    public Task Handle(CitationDetailsUpdatedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(CitationNibrsArresteeUpdatedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(LifecycleStatusChangedDomainEvent<Citation> e, CancellationToken ct) => TrackAsync(citations: [e.AggregateId], ct: ct);
    public Task Handle(CitationIssuedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(CitationChargeLinkedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(CitationChargeUnlinkedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(CitationSoftDeletedDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);
    public Task Handle(CitationRestoredDomainEvent e, CancellationToken ct) => TrackAsync(citations: [e.CitationId], ct: ct);

    /// <summary>
    /// A merge, unmerge or relink moves the person an arrest or citation is grouped by (its apprehension), or the
    /// person of an incident's offender, whom a Segment 9 line's arrest transaction number follows (T-936). The
    /// incident's own events carry the incident only as their aggregate, which the outbox keeps
    /// (<see cref="DomainEvent.AggregateId"/>), so they are tracked whichever delivery brings them; the record's NIBRS
    /// view recomputes either way.
    /// </summary>
    public Task Handle(NameLinkMovedDomainEvent e, CancellationToken ct) => e.RecordType switch
    {
        NameLinkRecordTypes.Arrest => TrackAsync(arrests: [e.RecordId], ct: ct),
        NameLinkRecordTypes.Citation => TrackAsync(citations: [e.RecordId], ct: ct),
        NameLinkRecordTypes.IncidentVictim or NameLinkRecordTypes.IncidentOffender when e.AggregateId != Guid.Empty =>
            TrackAsync(incidents: [e.AggregateId], ct: ct),
        _ => Task.CompletedTask,
    };

    public Task Handle(ArrestLinkedToIncidentDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], arrests: [e.ArrestId], ct: ct);
    public Task Handle(ArrestUnlinkedFromIncidentDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], arrests: [e.ArrestId], ct: ct);
    public Task Handle(CitationLinkedToIncidentDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], citations: [e.CitationId], ct: ct);
    public Task Handle(CitationUnlinkedFromIncidentDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], citations: [e.CitationId], ct: ct);
    public Task Handle(IncidentArrestLinkReportingChangedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], arrests: [e.ArrestId], ct: ct);
    public Task Handle(IncidentCitationLinkReportingChangedDomainEvent e, CancellationToken ct) => TrackAsync(incidents: [e.IncidentId], citations: [e.CitationId], ct: ct);

    private async Task TrackAsync(Guid[]? incidents = null, Guid[]? arrests = null, Guid[]? citations = null, CancellationToken ct = default)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        incidents ??= [];
        arrests ??= [];
        citations ??= [];

        // The agency of each record the event names, deleted records included (only the soft-delete filter is set
        // aside; the jurisdiction filter, and in a request the agency filter, still apply).
        var incidentAgencies = incidents.Length == 0 ? [] : await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && incidents.Contains(i.Id))
            .Select(i => new { i.Id, i.AgencyId })
            .ToListAsync(ct);
        var arrestAgencies = arrests.Length == 0 ? [] : await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => a.JurisdictionId == jurisdictionId && arrests.Contains(a.Id))
            .Select(a => new { a.Id, a.AgencyId })
            .ToListAsync(ct);
        var citationAgencies = citations.Length == 0 ? [] : await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.JurisdictionId == jurisdictionId && citations.Contains(c.Id))
            .Select(c => new { c.Id, c.AgencyId })
            .ToListAsync(ct);

        // A record the event names that these reads did not find is another agency's: in a request the agency filter
        // hides it, and with it every report row of that agency. Its share of the event is the outbox processor's,
        // whose delivery is jurisdiction-wide; without this the save would mark the event delivered. (Asked before
        // the check below, which in a request sees this agency's report rows only.)
        if (incidentAgencies.Count < incidents.Distinct().Count()
            || arrestAgencies.Count < arrests.Distinct().Count()
            || citationAgencies.Count < citations.Distinct().Count())
        {
            DomainEventDelivery.LeaveToOutbox();
        }

        // Nothing accepted, nothing to mark: most agencies, and every event before 1.15, stop here.
        if (!await db.NibrsReportStates.AnyAsync(s => s.Status != NibrsReportStatus.Deleted, ct))
            return;

        var agencies = incidentAgencies.Select(x => x.AgencyId)
            .Concat(arrestAgencies.Select(x => x.AgencyId))
            .Concat(citationAgencies.Select(x => x.AgencyId))
            .Distinct()
            .ToList();

        foreach (var agencyId in agencies)
        {
            await TrackAgencyAsync(
                jurisdictionId,
                await AgencyNibrsSettings.GetAsync(db, agencyId, ct),
                incidentAgencies.Where(x => x.AgencyId == agencyId).Select(x => x.Id).ToArray(),
                arrestAgencies.Where(x => x.AgencyId == agencyId).Select(x => x.Id).ToArray(),
                citationAgencies.Where(x => x.AgencyId == agencyId).Select(x => x.Id).ToArray(),
                ct);
        }
    }

    /// <summary>One agency's share of an event: every read inside <paramref name="settings"/>' agency.</summary>
    private async Task TrackAgencyAsync(
        Guid jurisdictionId, AgencyNibrsSettings settings, Guid[] incidents, Guid[] arrests, Guid[] citations, CancellationToken ct)
    {
        var agencyId = settings.AgencyId;
        var affected = await AffectedAsync(jurisdictionId, settings, incidents, arrests, citations, ct);
        var incidentIds = affected.Incidents.ToList();
        var recordIds = affected.Records.ToList();
        var rows = await db.NibrsReportStates
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && s.Status != NibrsReportStatus.Deleted)
            .Where(s => (s.SourceKind == NibrsReportSourceKind.Incident && incidentIds.Contains(s.SourceId))
                        || (s.SourceKind != NibrsReportSourceKind.Incident && recordIds.Contains(s.SourceId)))
            .ToListAsync(ct);
        if (rows.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var row in rows)
        {
            var current = await NibrsReportSources.CurrentAsync(db, row, _ => Task.FromResult(settings), ct);
            changed |= row.ApplyCurrent(current, now);
        }

        if (changed)
            await db.SaveChangesAsync(ct);
    }

    private sealed record Affected(HashSet<Guid> Incidents, HashSet<Guid> Records);

    /// <summary>
    /// The incidents and the arrests and citations whose reports the event can change, all of one agency: those it
    /// names, the incidents they are linked to, the other records of their apprehensions (for a deleted record, the
    /// same-day records it was grouped with), every incident those records are linked to, and the records linked to
    /// every one of those incidents, deleted incidents included.
    /// </summary>
    private async Task<Affected> AffectedAsync(
        Guid jurisdictionId, AgencyNibrsSettings settings, Guid[] incidents, Guid[] arrests, Guid[] citations, CancellationToken ct)
    {
        var agencyId = settings.AgencyId;
        var affected = new Affected([.. incidents], [.. arrests, .. citations]);

        // The links of the records the event names (all of this agency), read by their own ids so a deleted record's
        // incidents are found.
        if (arrests.Length > 0)
        {
            affected.Incidents.UnionWith(await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.JurisdictionId == jurisdictionId && arrests.Contains(l.ArrestId))
                .Select(l => l.IncidentId)
                .ToListAsync(ct));
        }
        if (citations.Length > 0)
        {
            affected.Incidents.UnionWith(await db.IncidentCitationLinks.AsNoTracking()
                .Where(l => l.JurisdictionId == jurisdictionId && citations.Contains(l.CitationId))
                .Select(l => l.IncidentId)
                .ToListAsync(ct));
        }

        void Add(NibrsArrestSet set)
        {
            foreach (var apprehension in set.Apprehensions)
                affected.Records.UnionWith(apprehension.Apprehension.Records.Select(r => r.Id));
            affected.Incidents.UnionWith(set.Links.Select(l => l.IncidentId));
        }

        // The same-day records a named record is (or, deleted, was) grouped with, then each one's apprehension.
        var (peerArrests, peerCitations) = await NibrsArresteeLoader.SameDayPeersAsync(db, jurisdictionId, arrests, citations, settings, ct);
        foreach (var (kind, ids) in new[]
                 {
                     (NibrsArrestSourceKind.Arrest, arrests.Concat(peerArrests).Distinct()),
                     (NibrsArrestSourceKind.Citation, citations.Concat(peerCitations).Distinct()),
                 })
        {
            foreach (var id in ids)
            {
                affected.Records.Add(id);
                Add(await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, kind, id, settings, ct));
            }
        }

        // The records linked to each incident of this agency, deleted incidents included: a deleted incident no longer
        // takes arrestees, so the apprehensions it took are reported otherwise. Its links are read by its id.
        var candidates = affected.Incidents.ToList();
        var ofAgency = await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && candidates.Contains(i.Id))
            .Select(i => i.Id)
            .ToListAsync(ct);
        affected.Incidents.IntersectWith(ofAgency);
        foreach (var incidentId in ofAgency)
            Add(await NibrsArresteeLoader.ForIncidentAsync(db, incidentId, jurisdictionId, settings, ct));

        return affected;
    }
}
