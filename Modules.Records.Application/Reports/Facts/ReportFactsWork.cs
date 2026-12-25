using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>What one pass of the worker did, for its log.</summary>
/// <param name="FirstFillsStarted">Agencies whose every record was queued for the first time.</param>
/// <param name="Refreshed">Whether the pass compared the facts with the records.</param>
/// <param name="RecordsQueuedByRefresh">Records the comparison found out of step and queued.</param>
/// <param name="RecordsBuilt">Records whose rows were built (written or found already right).</param>
/// <param name="Failures">Records whose build failed; each is logged and left to the next refresh.</param>
/// <param name="FirstFillsCompleted">Agencies whose facts may be read from now on.</param>
public sealed record ReportFactsPass(
    int FirstFillsStarted,
    bool Refreshed,
    int RecordsQueuedByRefresh,
    int RecordsBuilt,
    IReadOnlyList<ReportFactsFailure> Failures,
    int FirstFillsCompleted);

/// <summary>A record whose facts could not be built in a pass.</summary>
public sealed record ReportFactsFailure(string RecordType, Guid RecordId, Exception Error);

/// <summary>
/// One pass of <c>ReportFactsWorker</c> over one jurisdiction (roadmap 1.21, D34), in system mode, setting each agency
/// explicitly. It is the only writer of <see cref="ReportFactsState"/> and the only reader of the queue's work:
/// <list type="number">
/// <item>An agency with no state row (a new database, a new agency, the deploy that brings the facts) gets one, and every
/// one of its records is queued: the first fill. An agency whose rows another version of the builder wrote has every
/// record queued again (<see cref="ReportFactBuilder.Version"/>).</item>
/// <item>When asked (the worker's refresh, hourly by default: <c>ReportFacts:RefreshInterval</c>), the facts are compared
/// with the records in one query per type, and
/// only what differs is queued: a reportable record with no rows or rows of another revision, rows of a record that is no
/// longer reportable, and rows whose record is gone.</item>
/// <item>Requests that reach many records (a location, a charge, a whole agency) are expanded into the records they
/// reach.</item>
/// <item>The queue is worked off in batches of <see cref="BatchSize"/> records, each built by
/// <see cref="ReportFactBuilder"/> exactly as the projector builds it, and its rows deleted.</item>
/// <item>An agency whose first fill is queued and whose queue has run dry is marked filled: its reports may be read.</item>
/// </list>
/// The facts are never wiped: a record's rows are replaced, and only the rows of a record that no longer exists are
/// deleted, so a report run during a refresh reads every other record's rows as they were.
/// </summary>
public static class ReportFactsWork
{
    public const int BatchSize = 500;

    /// <param name="refresh">
    /// Also compare the facts with the records, and look for agencies by their records as well as by their settings (both
    /// read whole tables, so only once in a while; every agency set up has settings rows, so a new one is found at once).
    /// </param>
    public static async Task<ReportFactsPass> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, bool refresh, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();

        var started = await StartFirstFillsAsync(db, jurisdictionId, nowUtc, byRecords: refresh, cancellationToken);
        await RequeueForBuilderVersionAsync(db, jurisdictionId, nowUtc, cancellationToken);
        var queuedByRefresh = refresh ? await QueueRefreshAsync(db, jurisdictionId, nowUtc, cancellationToken) : 0;
        await ExpandAsync(db, jurisdictionId, nowUtc, cancellationToken);

        var built = 0;
        var failures = new List<ReportFactsFailure>();
        while (!cancellationToken.IsCancellationRequested)
        {
            var batch = await Queue(db)
                // What was queued by the time the pass began: a record a projector queues meanwhile, or one requeued
                // below, waits for the next pass, so one pass always ends.
                .Where(q => q.JurisdictionId == jurisdictionId && q.QueuedAtUtc <= nowUtc && ReportFactRecordTypes.Records.Contains(q.RecordType))
                .OrderBy(q => q.QueuedAtUtc)
                .ThenBy(q => q.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;

            var requeue = new List<ReportFactsQueueEntry>();
            foreach (var record in batch.GroupBy(q => (q.RecordType, q.RecordId)).Select(g => g.First()))
            {
                try
                {
                    var wrote = await ReportFactBuilder.BuildAsync(db, record.RecordType, record.RecordId, cancellationToken);
                    // An arrest or citation whose rows moved may have moved its incidents' clearance (D7).
                    if (wrote && record.RecordType is ReportFactRecordTypes.Arrest or ReportFactRecordTypes.Citation)
                        await BuildLinkedIncidentsAsync(db, record.RecordType, record.RecordId, cancellationToken);
                    built++;
                }
                catch (ReportFactsUnsettledException)
                {
                    // Saved during every attempt: a user is working on it. Build it again in a later batch.
                    requeue.Add(new ReportFactsQueueEntry(record.JurisdictionId, record.AgencyId, record.RecordType, record.RecordId, nowUtc.AddMilliseconds(1)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Logged by the worker. A record queued by a location, a charge or a setting has not moved itself,
                    // so its rows still carry its revision: they are marked built from none, and the next refresh
                    // queues it again (as it does a record with no rows).
                    failures.Add(new ReportFactsFailure(record.RecordType, record.RecordId, ex));
                    await MarkStaleAsync(db, record.RecordType, record.RecordId, cancellationToken);
                }
            }

            db.ReportFactsQueue.RemoveRange(batch);
            db.ReportFactsQueue.AddRange(requeue);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var row in batch.Concat(requeue))
                db.Detach(row);
        }

        var completed = await CompleteFirstFillsAsync(db, jurisdictionId, nowUtc, cancellationToken);
        return new ReportFactsPass(started, refresh, queuedByRefresh, built, failures, completed);
    }

    /// <summary>The revision a record's main row says it was built from when its build failed: none, so the refresh finds it.</summary>
    internal const long FailedBuildRevision = -1;

    /// <summary>
    /// Marks the main row of a record whose build failed as built from <see cref="FailedBuildRevision"/>, so the next
    /// refresh queues it even though the record itself has not moved. Its rows stay readable as they were.
    /// </summary>
    private static async Task MarkStaleAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        try
        {
            switch (recordType)
            {
                case ReportFactRecordTypes.Incident:
                    await db.IncidentFacts.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(f => f.IncidentId == recordId)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, FailedBuildRevision), cancellationToken);
                    break;
                case ReportFactRecordTypes.Arrest:
                    await db.ArrestFacts.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(f => f.ArrestId == recordId)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, FailedBuildRevision), cancellationToken);
                    break;
                case ReportFactRecordTypes.Citation:
                    await db.CitationFacts.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(f => f.CitationId == recordId)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, FailedBuildRevision), cancellationToken);
                    break;
                case ReportFactRecordTypes.Case:
                    await db.CaseFacts.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(f => f.CaseId == recordId)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.SourceVersion, FailedBuildRevision), cancellationToken);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The build's own failure is logged already; a record whose mark failed too waits for its next change.
        }
    }

    private static IQueryable<ReportFactsQueueEntry> Queue(IApplicationDbContext db) =>
        db.ReportFactsQueue.IgnoreQueryFilters([QueryFilterNames.Agency]);

    private static IQueryable<ReportFactsState> States(IApplicationDbContext db) =>
        db.ReportFactsStates.IgnoreQueryFilters([QueryFilterNames.Agency]);

    /// <summary>
    /// Every agency of the jurisdiction the records database knows (by its settings, which setting up an agency writes,
    /// and, when <paramref name="byRecords"/>, by its records) that has no state row yet: its state row is written and its
    /// whole agency queued, in one save.
    /// </summary>
    private static async Task<int> StartFirstFillsAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, bool byRecords, CancellationToken cancellationToken)
    {
        var known = await States(db).Where(s => s.JurisdictionId == jurisdictionId).Select(s => s.AgencyId).ToListAsync(cancellationToken);
        var agencies = await db.AgencyConfigurations.IgnoreQueryFilters([QueryFilterNames.Agency]).Select(c => c.AgencyId).Distinct().ToListAsync(cancellationToken);
        if (byRecords)
        {
            agencies.AddRange(await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).Select(i => i.AgencyId).Distinct().ToListAsync(cancellationToken));
            agencies.AddRange(await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).Select(a => a.AgencyId).Distinct().ToListAsync(cancellationToken));
            agencies.AddRange(await db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).Select(c => c.AgencyId).Distinct().ToListAsync(cancellationToken));
        }
        agencies = agencies
            .Where(a => a != Guid.Empty)
            .Except(known)
            .Distinct()
            .ToList();
        if (agencies.Count == 0)
            return 0;

        foreach (var agencyId in agencies)
        {
            db.ReportFactsStates.Add(new ReportFactsState(jurisdictionId, agencyId, nowUtc, ReportFactBuilder.Version));
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(jurisdictionId, agencyId, ReportFactRecordTypes.Agency, agencyId, nowUtc));
        }
        await db.SaveChangesAsync(cancellationToken);
        DetachAll(db);
        return agencies.Count;
    }

    /// <summary>
    /// Every agency whose rows were built by another version of the builder has its every record queued again, in the
    /// save that records the new version. Its first fill, if finished, stays finished: the reports read the older rows,
    /// marked refreshing, until the queue runs dry.
    /// </summary>
    private static async Task RequeueForBuilderVersionAsync(IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var behind = await States(db)
            .Where(s => s.JurisdictionId == jurisdictionId && s.BuilderVersion != ReportFactBuilder.Version)
            .ToListAsync(cancellationToken);
        if (behind.Count == 0)
            return;
        foreach (var state in behind)
        {
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(jurisdictionId, state.AgencyId, ReportFactRecordTypes.Agency, state.AgencyId, nowUtc));
            state.Requeued(ReportFactBuilder.Version);
        }
        await db.SaveChangesAsync(cancellationToken);
        DetachAll(db);
    }

    /// <summary>
    /// The maintenance refresh (D34): one comparison per record type of the facts with the records, queueing only what
    /// differs, for the agencies whose first fill has finished (the others have every record queued already).
    /// </summary>
    private static async Task<int> QueueRefreshAsync(IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var filled = await States(db)
            .Where(s => s.JurisdictionId == jurisdictionId && s.FirstFillCompletedAtUtc != null)
            .ToListAsync(cancellationToken);
        if (filled.Count == 0)
            return 0;
        var agencies = filled.Select(s => s.AgencyId).ToList();

        var stale = (await ReportFactsRefresh.StaleAsync(db, agencies, cancellationToken)).Distinct().ToList();
        foreach (var (agencyId, type, id) in stale)
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(jurisdictionId, agencyId, type, id, nowUtc));
        foreach (var state in filled)
            state.Refreshed(nowUtc);
        await db.SaveChangesAsync(cancellationToken);
        DetachAll(db);
        return stale.Count;
    }

    /// <summary>Turns each request for a location, a charge or a whole agency into a row for every record it reaches.</summary>
    private static async Task ExpandAsync(IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var requests = await Queue(db)
            .Where(q => q.JurisdictionId == jurisdictionId && !ReportFactRecordTypes.Records.Contains(q.RecordType))
            .OrderBy(q => q.QueuedAtUtc)
            .ToListAsync(cancellationToken);
        if (requests.Count == 0)
            return;

        var records = new List<(Guid AgencyId, string Type, Guid Id)>();
        foreach (var request in requests)
            records.AddRange(await ReachAsync(db, request, cancellationToken));

        foreach (var (agencyId, type, id) in records.Distinct())
            db.ReportFactsQueue.Add(new ReportFactsQueueEntry(jurisdictionId, agencyId, type, id, nowUtc));
        db.ReportFactsQueue.RemoveRange(requests);
        await db.SaveChangesAsync(cancellationToken);
        DetachAll(db);
    }

    private static async Task<IEnumerable<(Guid AgencyId, string Type, Guid Id)>> ReachAsync(
        IApplicationDbContext db, ReportFactsQueueEntry request, CancellationToken cancellationToken)
    {
        var incidents = db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var arrests = db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var citations = db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var cases = db.Cases.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        var id = request.RecordId;

        switch (request.RecordType)
        {
            case ReportFactRecordTypes.Agency:
                return (await incidents.Where(i => i.AgencyId == id).Select(i => i.Id).ToListAsync(cancellationToken)).Select(r => (id, ReportFactRecordTypes.Incident, r))
                    .Concat((await arrests.Where(a => a.AgencyId == id).Select(a => a.Id).ToListAsync(cancellationToken)).Select(r => (id, ReportFactRecordTypes.Arrest, r)))
                    .Concat((await citations.Where(c => c.AgencyId == id).Select(c => c.Id).ToListAsync(cancellationToken)).Select(r => (id, ReportFactRecordTypes.Citation, r)))
                    .Concat((await cases.Where(c => c.AgencyId == id).Select(c => c.Id).ToListAsync(cancellationToken)).Select(r => (id, ReportFactRecordTypes.Case, r)))
                    .ToList();

            case ReportFactRecordTypes.Location:
                return (await incidents.Where(i => i.LocationId == id).Select(i => new { i.AgencyId, i.Id }).ToListAsync(cancellationToken)).Select(r => (r.AgencyId, ReportFactRecordTypes.Incident, r.Id))
                    .Concat((await arrests.Where(a => a.LocationId == id).Select(a => new { a.AgencyId, a.Id }).ToListAsync(cancellationToken)).Select(r => (r.AgencyId, ReportFactRecordTypes.Arrest, r.Id)))
                    .Concat((await citations.Where(c => c.LocationId == id).Select(c => new { c.AgencyId, c.Id }).ToListAsync(cancellationToken)).Select(r => (r.AgencyId, ReportFactRecordTypes.Citation, r.Id)))
                    .ToList();

            case ReportFactRecordTypes.Charge:
                var arrestIds = db.ArrestChargeLinks.Where(l => l.ChargeId == id).Select(l => l.ArrestId);
                var citationIds = db.CitationChargeLinks.Where(l => l.ChargeId == id).Select(l => l.CitationId);
                return (await arrests.Where(a => arrestIds.Contains(a.Id)).Select(a => new { a.AgencyId, a.Id }).ToListAsync(cancellationToken)).Select(r => (r.AgencyId, ReportFactRecordTypes.Arrest, r.Id))
                    .Concat((await citations.Where(c => citationIds.Contains(c.Id)).Select(c => new { c.AgencyId, c.Id }).ToListAsync(cancellationToken)).Select(r => (r.AgencyId, ReportFactRecordTypes.Citation, r.Id)))
                    .ToList();

            default:
                return [];
        }
    }

    private static async Task BuildLinkedIncidentsAsync(IApplicationDbContext db, string recordType, Guid recordId, CancellationToken cancellationToken)
    {
        var incidentIds = recordType == ReportFactRecordTypes.Arrest
            ? await db.IncidentArrestLinks.Where(l => l.ArrestId == recordId).Select(l => l.IncidentId).Distinct().ToListAsync(cancellationToken)
            : await db.IncidentCitationLinks.Where(l => l.CitationId == recordId).Select(l => l.IncidentId).Distinct().ToListAsync(cancellationToken);
        foreach (var incidentId in incidentIds)
            await ReportFactBuilder.BuildIncidentAsync(db, incidentId, cancellationToken);
    }

    /// <summary>Marks filled every agency of the jurisdiction whose first fill is queued and whose queue has run dry.</summary>
    private static async Task<int> CompleteFirstFillsAsync(IApplicationDbContext db, Guid jurisdictionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var filling = await States(db)
            .Where(s => s.JurisdictionId == jurisdictionId && s.FirstFillCompletedAtUtc == null)
            .ToListAsync(cancellationToken);
        var completed = 0;
        foreach (var state in filling)
        {
            if (await ReportFactsReadiness.HasQueuedAsync(db, jurisdictionId, state.AgencyId, cancellationToken))
                continue;
            state.CompleteFirstFill(nowUtc);
            completed++;
        }
        if (completed > 0)
            await db.SaveChangesAsync(cancellationToken);
        DetachAll(db);
        return completed;
    }

    private static void DetachAll(IApplicationDbContext db) => db.DetachAllTracked();
}

/// <summary>
/// The maintenance refresh's comparisons (D34): per record type, the records whose facts are out of step with them. A
/// reportable record (D2) with no rows, or whose main row was built from another revision; a record with rows that is no
/// longer reportable; and rows whose record is gone. Each is one query, so the refresh never builds inline.
/// </summary>
internal static class ReportFactsRefresh
{
    private sealed record StaleRecord(Guid AgencyId, Guid Id);

    /// <summary>Every record of <paramref name="agencies"/> whose facts are out of step, by type.</summary>
    public static async Task<List<(Guid AgencyId, string Type, Guid Id)>> StaleAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken)
    {
        var stale = new List<(Guid AgencyId, string Type, Guid Id)>();
        async Task AddAsync(string type, params IQueryable<StaleRecord>[] queries)
        {
            foreach (var query in queries)
                stale.AddRange((await query.ToListAsync(cancellationToken)).Select(r => (r.AgencyId, type, r.Id)));
        }

        var incidentFacts = db.IncidentFacts.IgnoreQueryFilters([QueryFilterNames.Agency]);
        var incidents = db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        await AddAsync(ReportFactRecordTypes.Incident,
            incidents
                .Where(i => agencies.Contains(i.AgencyId))
                .Where(i => (!i.IsDeleted && i.Status != RecordStatus.Draft && i.Status != RecordStatus.Voided
                             && !incidentFacts.Any(f => f.IncidentId == i.Id && f.SourceVersion == i.Version && f.SourceContentVersion == i.ContentVersion))
                            || ((i.IsDeleted || i.Status == RecordStatus.Draft || i.Status == RecordStatus.Voided) && incidentFacts.Any(f => f.IncidentId == i.Id)))
                .Select(i => new StaleRecord(i.AgencyId, i.Id)),
            incidentFacts
                .Where(f => agencies.Contains(f.AgencyId) && !incidents.Any(i => i.Id == f.IncidentId))
                .Select(f => new StaleRecord(f.AgencyId, f.IncidentId)));

        var arrestFacts = db.ArrestFacts.IgnoreQueryFilters([QueryFilterNames.Agency]);
        var arrests = db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        await AddAsync(ReportFactRecordTypes.Arrest,
            arrests
                .Where(a => agencies.Contains(a.AgencyId))
                .Where(a => (!a.IsDeleted && a.Status != RecordStatus.Draft && a.Status != RecordStatus.Voided
                             && !arrestFacts.Any(f => f.ArrestId == a.Id && f.SourceVersion == a.Version && f.SourceContentVersion == a.ContentVersion))
                            || ((a.IsDeleted || a.Status == RecordStatus.Draft || a.Status == RecordStatus.Voided) && arrestFacts.Any(f => f.ArrestId == a.Id)))
                .Select(a => new StaleRecord(a.AgencyId, a.Id)),
            arrestFacts
                .Where(f => agencies.Contains(f.AgencyId) && !arrests.Any(a => a.Id == f.ArrestId))
                .Select(f => new StaleRecord(f.AgencyId, f.ArrestId)));

        var citationFacts = db.CitationFacts.IgnoreQueryFilters([QueryFilterNames.Agency]);
        var citations = db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        await AddAsync(ReportFactRecordTypes.Citation,
            citations
                .Where(c => agencies.Contains(c.AgencyId))
                .Where(c => (!c.IsDeleted && c.IsIssued
                             && !citationFacts.Any(f => f.CitationId == c.Id && f.SourceVersion == c.Version && f.SourceContentVersion == c.ContentVersion))
                            || ((c.IsDeleted || !c.IsIssued) && citationFacts.Any(f => f.CitationId == c.Id)))
                .Select(c => new StaleRecord(c.AgencyId, c.Id)),
            citationFacts
                .Where(f => agencies.Contains(f.AgencyId) && !citations.Any(c => c.Id == f.CitationId))
                .Select(f => new StaleRecord(f.AgencyId, f.CitationId)));

        var caseFacts = db.CaseFacts.IgnoreQueryFilters([QueryFilterNames.Agency]);
        var cases = db.Cases.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]);
        // A case counts while it is not deleted and its incident is reportable (D2).
        var reportableIncidents = incidents.Where(i => !i.IsDeleted && i.Status != RecordStatus.Draft && i.Status != RecordStatus.Voided);
        await AddAsync(ReportFactRecordTypes.Case,
            cases
                .Where(c => agencies.Contains(c.AgencyId))
                .Where(c => (!c.IsDeleted && reportableIncidents.Any(i => i.Id == c.IncidentId)
                             && !caseFacts.Any(f => f.CaseId == c.Id && f.SourceVersion == c.Version))
                            || ((c.IsDeleted || !reportableIncidents.Any(i => i.Id == c.IncidentId)) && caseFacts.Any(f => f.CaseId == c.Id)))
                .Select(c => new StaleRecord(c.AgencyId, c.Id)),
            caseFacts
                .Where(f => agencies.Contains(f.AgencyId) && !cases.Any(c => c.Id == f.CaseId))
                .Select(f => new StaleRecord(f.AgencyId, f.CaseId)));

        // The areas of a record that is gone altogether (1.12 PR 6b): an order carried out by an older program, after a rollback, did not know them.
        // Its own rows are gone, so nothing above finds it.
        var areas = db.ReportFactAreas.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(a => agencies.Contains(a.AgencyId));
        await AddAsync(ReportFactRecordTypes.Incident, Gone(ReportFactRecordTypes.Incident, incidents.Select(i => i.Id)));
        await AddAsync(ReportFactRecordTypes.Arrest, Gone(ReportFactRecordTypes.Arrest, arrests.Select(a => a.Id)));
        await AddAsync(ReportFactRecordTypes.Citation, Gone(ReportFactRecordTypes.Citation, citations.Select(c => c.Id)));

        return stale;

        IQueryable<StaleRecord> Gone(string type, IQueryable<Guid> records) =>
            areas.Where(a => a.RecordType == type && !records.Any(id => id == a.RecordId)).Select(a => new StaleRecord(a.AgencyId, a.RecordId));
    }
}
