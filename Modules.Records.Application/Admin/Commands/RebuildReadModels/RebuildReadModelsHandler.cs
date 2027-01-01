using System.Collections.Concurrent;
using System.Diagnostics;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

public sealed class RebuildReadModelsHandler
    : IRequestHandler<RebuildReadModelsCommand, RebuildReadModelsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    private readonly IRecordRestrictionMaintenance? _restrictions;

    // What the rebuild could not settle: it finishes everything else first, then fails.
    private readonly List<Exception> _unsettled = [];

    public RebuildReadModelsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IRecordRestrictionMaintenance? restrictions = null)
    {
        _db             = db;
        _tenantProvider = tenantProvider;
        _restrictions   = restrictions;
    }

    /// <summary>The code of the refusal when a rebuild of the jurisdiction is already running.</summary>
    public const string AlreadyRunningCode = "read-models.rebuild.running";

    // One rebuild per jurisdiction at a time: two at once would only write the same rows against each other, and what must
    // not run beside a rebuild holds this (CourtOrderRepeat.TryHoldRebuilds). The app runs as one process, so a process-wide
    // set is the whole guard. Each entry completes when its rebuild ends, so a reader can wait for it (WhenIdleAsync).
    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Running = new();

    // How many rebuilds of each jurisdiction have started since the process did, so a reader can tell that one began
    // while it read (StartedCount).
    private static readonly ConcurrentDictionary<Guid, long> Started = new();

    /// <summary>
    /// Completes when no rebuild of the jurisdiction is running: at once when none is. A search waits for it (roadmap
    /// 1.14, A6): the rebuild runs because rows may be missing (after an upgrade that added a kind of match key, say), and
    /// a search before it has added them would answer "nothing found".
    /// </summary>
    public static Task WhenIdleAsync(Guid jurisdictionId) =>
        Running.TryGetValue(jurisdictionId, out var running) ? running.Task : Task.CompletedTask;

    /// <summary>How many rebuilds of the jurisdiction have started: a reader that saw it change read across one.</summary>
    public static long StartedCount(Guid jurisdictionId) => Started.GetValueOrDefault(jurisdictionId);

    public async Task<RebuildReadModelsResult> Handle(
        RebuildReadModelsCommand request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        using var running = Begin(jurisdictionId);
        return await RebuildAsync(cancellationToken);
    }

    /// <summary>Marks a rebuild of the jurisdiction as running until disposed, or refuses when one is.</summary>
    internal static IDisposable Begin(Guid jurisdictionId)
    {
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Running.TryAdd(jurisdictionId, running))
            throw new DomainException(AlreadyRunningCode,
                "A rebuild of the read models is already running. Wait for it to finish, then run it again if the lists are still wrong.");
        Started.AddOrUpdate(jurisdictionId, 1, (_, count) => count + 1);
        return new RunningRebuild(jurisdictionId, running);
    }

    private sealed class RunningRebuild(Guid jurisdictionId, TaskCompletionSource running) : IDisposable
    {
        public void Dispose()
        {
            Running.TryRemove(new KeyValuePair<Guid, TaskCompletionSource>(jurisdictionId, running));
            running.TrySetResult();
        }
    }

    private async Task<RebuildReadModelsResult> RebuildAsync(CancellationToken cancellationToken)
    {
        // Every record's read model is rebuilt, restricted ones included, whoever asks (roadmap 1.3, D19).
        using var system = SystemAccess.Begin();
        var sw  = Stopwatch.StartNew();
        var jid = _tenantProvider.GetJurisdictionId();
        _unsettled.Clear();

        // No table is emptied: each type's rows are compared with what the records make of them now, and only a row that is
        // missing, wrong or left without a record is written (RebuildRowsAsync). A reader meanwhile finds every record it
        // would find without the rebuild. Clearing the tables first, as the rebuild once did, answered "not found" for
        // every record of the jurisdiction until the rows were back.

        // ── 1. Names (global filter excludes soft-deleted) ───────────────────
        var namesRebuilt = await RebuildRowsAsync(_db.NameReadModels, async () =>
        {
            var urls = await PrimaryMugshotUrlsAsync(jid, cancellationToken);
            var records = await _db.Names
                .AsNoTracking()
                .Where(n => n.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            // The rows come from the mapping the projection writes them with (NameReadModel.From), so the two cannot drift.
            return records.Select(n => NameReadModel.From(n, urls.GetValueOrDefault((MugshotOwnerTypes.Name, n.Id)))).ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 2. Name match keys (search before create) ────────────────────────
        var (settledNames, nameMatchKeysRebuilt) = await RebuildMatchKeysAsync(jid, cancellationToken);
        // (A name saved since it was read here is settled at the end of the rebuild, step 13.)
        // Keys may have been written just now (new kinds of key included after an upgrade), and a scan running meanwhile
        // read them part-written, so the next duplicate scan looks at every name.
        await NameDuplicateScanRequests.RequestFullScanAsync(_db, jid, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 3. Arrests ───────────────────────────────────────────────────────
        // The rebuild looks at every agency's rows of the jurisdiction, so it must read every agency's aggregates too, even
        // when a signed-in user triggered it (#118): a row whose record it did not read would be removed.
        var arrestsRebuilt = await RebuildRowsAsync(_db.ArrestReadModels, async () =>
        {
            var urls = await PrimaryMugshotUrlsAsync(jid, cancellationToken);
            var records = await _db.Arrests
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(a => a.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            return records.Select(a => ArrestReadModel.From(a, urls.GetValueOrDefault((MugshotOwnerTypes.Arrest, a.Id)))).ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 4. Citations ─────────────────────────────────────────────────────
        var citationsRebuilt = await RebuildRowsAsync(_db.CitationReadModels, async () =>
            (await _db.Citations
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(c => c.JurisdictionId == jid)
                .ToListAsync(cancellationToken))
            .Select(CitationReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 5. Incidents (include soft-deleted — they stay in read model as IsDeleted=true) ──
        var incidentsRebuilt = await RebuildRowsAsync(_db.IncidentReadModels, async () =>
        {
            var records = await _db.AllIncidentsWithDeleted
                .AsNoTracking()
                .Where(i => i.JurisdictionId == jid)
                .ToListAsync(cancellationToken);

            // Pre-compute the counts of live arrests and citations per incident: a deleted one keeps its link but is not
            // counted (roadmap 1.3, D30), nor a sealed one (3.3 D25), as the projection counts them.
            var arrestCounts = await LiveIncidentLinks.CountByIncidentAsync(
                LiveIncidentLinks.CountedArrests(_db).Where(l => l.JurisdictionId == jid).Select(l => l.IncidentId), cancellationToken);
            var citationCounts = await LiveIncidentLinks.CountByIncidentAsync(
                LiveIncidentLinks.CountedCitations(_db).Where(l => l.JurisdictionId == jid).Select(l => l.IncidentId), cancellationToken);
            return records
                .Select(i => IncidentReadModel.From(i, arrestCounts.GetValueOrDefault(i.Id), citationCounts.GetValueOrDefault(i.Id)))
                .ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 5b. Cases (every agency's, like the incidents they hang off) ─────
        var casesRebuilt = await RebuildRowsAsync(_db.CaseReadModels, async () =>
        {
            var records = await _db.Cases
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(c => c.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var incidentById = await CaseIncident.ReadForCasesAsync(_db, jid, cancellationToken);
            var progressByCase = await CaseActivityClock.ReadAsync(_db, records, jid, cancellationToken);
            var filingByCase = await CaseFilingClock.ReadAsync(_db, records, jid, cancellationToken);
            return records
                .Select(c => CaseReadModel.From(
                    c,
                    incidentById.GetValueOrDefault(c.IncidentId),
                    (progressByCase.GetValueOrDefault(c.Id) ?? CaseProgress.None) with
                    {
                        Filing = filingByCase.GetValueOrDefault(c.Id) ?? CaseFilingState.None,
                    }))
                .ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 6. Arrest links ──────────────────────────────────────────────────
        // The rows come from the mapping the projection writes them with (IncidentArrestLinkReadModel.From). A link is
        // removed from its table when it is unlinked, so a row with no link goes.
        var arrestLinksRebuilt = await RebuildRowsAsync(_db.IncidentArrestLinkReadModels, async () =>
        {
            var links = await _db.IncidentArrestLinks
                .AsNoTracking()
                .Where(l => l.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var numbers = await IncidentNumbersAsync(jid, cancellationToken);
            return links.Select(l =>
            {
                var (recordNumber, incidentNum) = numbers.GetValueOrDefault(l.IncidentId, (0, string.Empty));
                return IncidentArrestLinkReadModel.From(l, recordNumber, incidentNum);
            }).ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 7. Citation links ────────────────────────────────────────────────
        var citationLinksRebuilt = await RebuildRowsAsync(_db.IncidentCitationLinkReadModels, async () =>
        {
            var links = await _db.IncidentCitationLinks
                .AsNoTracking()
                .Where(l => l.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var numbers = await IncidentNumbersAsync(jid, cancellationToken);
            return links.Select(l =>
            {
                var (recordNumber, incidentNum) = numbers.GetValueOrDefault(l.IncidentId, (0, string.Empty));
                return IncidentCitationLinkReadModel.From(l, recordNumber, incidentNum);
            }).ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 8. Mugshots ──────────────────────────────────────────────────────
        var mugshotsRebuilt = await RebuildRowsAsync(_db.MugshotReadModels, async () =>
            (await _db.Mugshots
                .AsNoTracking()
                .Where(m => m.JurisdictionId == jid)
                .ToListAsync(cancellationToken))
            .Select(MugshotReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 9. Mugshot links ─────────────────────────────────────────────────
        var mugshotLinksRebuilt = await RebuildRowsAsync(_db.MugshotLinkReadModels, async () =>
            (await _db.MugshotLinks
                .AsNoTracking()
                .Where(l => l.JurisdictionId == jid)
                .ToListAsync(cancellationToken))
            .Select(MugshotLinkReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 10. Involvements (every index, every agency) ─────────────────────
        // Unlinked involvements are soft-deleted and stay out of the read model.
        var involvementsRebuilt = await RebuildRowsAsync(_db.InvolvementReadModels, async () =>
        {
            var nameInvolvements = await _db.NameInvolvements
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(x => x.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var locationInvolvements = await _db.LocationInvolvements
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(x => x.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var propertyInvolvements = await _db.PropertyInvolvements
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(x => x.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var vehicleInvolvements = await _db.VehicleInvolvements
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(x => x.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            return nameInvolvements.Cast<InvolvementLink>()
                .Concat(locationInvolvements)
                .Concat(propertyInvolvements)
                .Concat(vehicleInvolvements)
                .Select(InvolvementReadModel.From)
                .ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 11. The property index (every agency's items) ────────────────────
        // Agency filter off: an item that cannot be told apart is its agency's only (roadmap 1.10,
        // D6), and the rebuild must keep every agency's. Deleted items have no row.
        var propertyItemsRebuilt = await RebuildRowsAsync(_db.PropertyItemReadModels, async () =>
            (await _db.PropertyItems
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(p => p.JurisdictionId == jid)
                .ToListAsync(cancellationToken))
            .Select(PropertyItemReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 12. The vehicle index (every agency's vehicles) ──────────────────
        // Agency filter off: an unidentified vehicle is its agency's only (roadmap 1.9, D1), and the rebuild
        // must keep every agency's. Deleted vehicles have no row.
        var vehiclesRebuilt = await RebuildRowsAsync(_db.VehicleReadModels, async () =>
        {
            var vehicles = await _db.Vehicles
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Include(v => v.Plates)
                .Where(v => v.JurisdictionId == jid)
                .ToListAsync(cancellationToken);
            var zoneOf = await VehicleRules.RecordingZonesAsync(_db, vehicles, cancellationToken);
            return vehicles.Select(v => VehicleReadModel.From(v, zoneOf)).ToList();
        }, row => row.Id, jid, cancellationToken);

        // ── 12a. Field contacts (every agency's) ─────────────────────────────
        // Deleted ones included, as for the incidents: their row stays, flagged IsDeleted (roadmap 1.17, D17, D19). One that was disposed of
        // has no row (D20), and the Disposed filter leaves it out.
        var fieldContactsRebuilt = await RebuildRowsAsync(_db.FieldContactReadModels, async () =>
            (await _db.FieldContacts
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(c => c.JurisdictionId == jid)
                .ToListAsync(cancellationToken))
            .Select(FieldContactReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 13. The match keys of names saved while the rebuild ran ──────────
        // Unlike a row, a set of keys is not told by one key: a projection that wrote a name's keys between step 2's read
        // of the keys and its save, for a name renamed meanwhile, did not collide with the rebuild's (the two sets share
        // no surname form), and both were left. That projection found the name unmoved and stopped, so the rebuild looks
        // again itself: the keys of every name saved since it read them, or whose save failed there, are written from the
        // name as it stands now. A save that commits after this finds one set and replaces it whole. Last, so that a name
        // that cannot be settled fails the rebuild with every type's rows in place, and only after every other name has
        // had its turn: one name that is being saved over and over does not leave the names after it with two sets.
        var revisionsNow = await _db.Names
            .Where(n => n.JurisdictionId == jid)
            .OrderBy(n => n.Id)
            .Select(n => new { n.Id, n.Version, n.ContentVersion })
            .ToListAsync(cancellationToken);
        var keysWrittenAgain = false;
        foreach (var now in revisionsNow)
        {
            if (settledNames.TryGetValue(now.Id, out var read) && read == new RecordRevision(now.Version, now.ContentVersion))
                continue;
            try
            {
                keysWrittenAgain |= await SettleMatchKeysAsync(now.Id, cancellationToken);
            }
            catch (NameMatchKeysUnsettledException ex)
            {
                // Only the sync's own "the name keeps moving" lets the rebuild go on to the next name. Any other
                // failure is not about this name and ends the rebuild, as it would anywhere else: a read that fails
                // (the database out of reach) at once, a save that fails after the rounds SettleMatchKeysAsync gives
                // it, since a save lost to another writer of the keys fails the same way.
                // The sync that gave up may have written keys, so the scan is asked for; once too often at worst.
                keysWrittenAgain = true;
                _unsettled.Add(ex);
            }
        }
        // A duplicate scan that ran since step 2 asked for a full one read the keys this step has just replaced, and
        // a pair it queued from them would stay queued, so the next scan looks at every name once more. Not for a
        // name whose keys were right already (one that was only locked, say).
        if (keysWrittenAgain)
            await NameDuplicateScanRequests.RequestFullScanNowAsync(_db, jid, cancellationToken);

        // Restrictions and access grants are recomputed from the records too (roadmap 1.3, D14).
        if (_restrictions is not null)
            await _restrictions.RecomputeAsync(jid, cancellationToken);

        if (_unsettled.Count > 0)
            throw new InvalidOperationException(
                "The read models are rebuilt, but some rows could not be settled; usually their records were saved during every " +
                $"attempt to write them. Run the rebuild again. {string.Join(" ", _unsettled.Select(e => e.Message).Distinct())}",
                new AggregateException(_unsettled));

        sw.Stop();
        return new RebuildReadModelsResult(
            NamesRebuilt:          namesRebuilt,
            ArrestsRebuilt:        arrestsRebuilt,
            CitationsRebuilt:      citationsRebuilt,
            IncidentsRebuilt:      incidentsRebuilt,
            ArrestLinksRebuilt:    arrestLinksRebuilt,
            CitationLinksRebuilt:  citationLinksRebuilt,
            MugshotsRebuilt:       mugshotsRebuilt,
            MugshotLinksRebuilt:   mugshotLinksRebuilt,
            CasesRebuilt:          casesRebuilt,
            InvolvementsRebuilt:   involvementsRebuilt,
            NameMatchKeysRebuilt:  nameMatchKeysRebuilt,
            PropertyItemsRebuilt:  propertyItemsRebuilt,
            VehiclesRebuilt:       vehiclesRebuilt,
            FieldContactsRebuilt:  fieldContactsRebuilt,
            Elapsed:               sw.Elapsed);
    }

    /// <summary>
    /// The photo each name's and arrest's lists show, from the mugshot links and mugshots as they stand, as the
    /// projections take it (<see cref="MugshotPreviews"/>).
    /// </summary>
    private async Task<IReadOnlyDictionary<(string OwnerType, Guid OwnerId), string?>> PrimaryMugshotUrlsAsync(Guid jid, CancellationToken cancellationToken)
    {
        var mugshots = await _db.Mugshots
            .AsNoTracking()
            .Where(m => m.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var links = await _db.MugshotLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        return MugshotPreviews.PrimaryUrls(links, mugshots, await SealedMugshots.Ids(_db).ToHashSetAsync(cancellationToken));
    }

    /// <summary>The numbers a link's row copies from its incident, read from the incident itself, deleted ones included.</summary>
    private async Task<Dictionary<Guid, (long RecordNumber, string IncidentNum)>> IncidentNumbersAsync(Guid jid, CancellationToken cancellationToken) =>
        (await _db.AllIncidentsWithDeleted
            .Where(i => i.JurisdictionId == jid)
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
            .ToListAsync(cancellationToken))
        .ToDictionary(i => i.Id, i => (i.RecordNumber, i.IncidentNum));

    /// <summary>
    /// How many rows one save of the rebuild writes, each time it writes a type's rows. A save fails as a whole when one of
    /// its rows was written by a projection meanwhile, and holds its rows until it commits, so it must not be the whole
    /// type: after an upgrade that changed what a row says that is every row. What failed is written again in smaller saves,
    /// in the end one row each, so that a record that is being saved keeps no other record's row waiting.
    /// </summary>
    private static readonly int[] RowsPerSave = [500, 50, 1];

    /// <summary>How many times the rebuild writes a type's rows before it gives up on them.</summary>
    private static readonly int MaxAttempts = RowsPerSave.Length;

    /// <summary>
    /// Writes a name's match keys from the name as it stands, and does not leave before a sync of them has finished
    /// with the name unmoved. A sync gives up when the name was saved during each of its attempts, and by then it has
    /// written keys older than the name: a projection leaves that to the outbox, which delivers its event again, but
    /// the rebuild has no event, so it runs the sync again itself (up to <see cref="MaxAttempts"/> times, each of
    /// several attempts; a name still being saved after that throws, and the rebuild, once it has settled the other
    /// names, fails and says so rather than leave keys nothing would correct).
    /// </summary>
    /// <returns>Whether any of the syncs wrote the name's keys.</returns>
    private async Task<bool> SettleMatchKeysAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var wrote = false;
        for (var round = 1; ; round++)
        {
            try
            {
                return await NameMatchKeyReadModelSync.SyncAsync(_db, nameId, cancellationToken) || wrote;
            }
            catch (NameMatchKeysUnsettledException) when (round < MaxAttempts)
            {
                // The name moved during every attempt of this round, and an attempt that found other keys than the
                // name's wrote them. Again, from the name as it stands now.
                wrote = true;
            }
            catch (DbUpdateException) when (round < MaxAttempts)
            {
                // Its last attempt lost to another writer of the set and wrote nothing, but an earlier attempt of
                // the round may have written. Again.
                wrote = true;
            }
        }
    }

    /// <summary>
    /// Brings a type's rows to what the records make of them: removes a row that has no record (any more), adds one that is
    /// missing, writes the columns of one that differs, and leaves every other row alone. No row is taken away to be put
    /// back, so a reader finds a record's row before, during and after it.
    /// <para>
    /// The projections keep running while the rebuild does. The rows are read before the records, so a row that differs is
    /// behind its record or wrong, never ahead of it. What a projection writes after that read is told in one of two ways.
    /// Either the save fails (it adds a row that is there now, or changes one that is gone or has another content version),
    /// and nothing of that save is written. Or the save writes over the projection's newer row, and then nothing else would
    /// put it right, since that projection has stopped. So the rebuild does what a projection does
    /// (<see cref="RecordReadModelSync"/>): it looks again at every row it wrote or failed to write, and is done when it
    /// finds nothing more to write. A record saved after that last look is its own projection's to follow.
    /// </para>
    /// </summary>
    /// <param name="rebuild">Reads the records and makes every row of the type, tracked by nothing.</param>
    /// <returns>How many rows the records make.</returns>
    private async Task<int> RebuildRowsAsync<TRow>(
        DbSet<TRow> rows, Func<Task<List<TRow>>> rebuild, Func<TRow, Guid> idOf, Guid jurisdictionId, CancellationToken cancellationToken)
        where TRow : class
    {
        HashSet<Guid>? toCheck = null; // Every row, the first time; then the ones the last look wrote or failed to.
        DbUpdateException? lastFailure = null;
        for (var attempt = 1; ; attempt++)
        {
            // Not tracked: a save goes through everything the context tracks, so it tracks the rows it writes and no others.
            var present = await InJurisdiction(rows, jurisdictionId).AsNoTracking().ToDictionaryAsync(idOf, cancellationToken);
            var rebuilt = await rebuild();

            var written = new HashSet<Guid>();
            var staged = 0;

            // A row without a record: it was read before the records were, so its record is not a newer one. These go first,
            // since one may hold what must be unique of a row to add (a case's incident).
            var recordIds = rebuilt.Select(idOf).ToHashSet();
            foreach (var (id, row) in present)
            {
                if (recordIds.Contains(id) || toCheck?.Contains(id) == false)
                    continue;
                rows.Remove(row);
                await StagedAsync(id);
            }

            foreach (var row in rebuilt)
            {
                var id = idOf(row);
                if (toCheck?.Contains(id) == false)
                    continue;
                if (!present.TryGetValue(id, out var current))
                {
                    rows.Add(row);
                }
                else
                {
                    // Tracked as it was read, so that the save writes only the columns that differ.
                    rows.Attach(current);
                    if (!_db.CopyValues(target: current, source: row))
                    {
                        _db.Detach(current);
                        continue;
                    }
                }
                await StagedAsync(id);
            }
            await SaveStagedAsync();

            if (written.Count == 0)
                return rebuilt.Count;
            if (attempt > MaxAttempts)
            {
                // The last look wrote nothing. A record that is saved at every look must not cost the types after this one
                // their turn, so the rebuild goes on and says so at its end.
                _db.DetachAllTracked();
                _unsettled.Add(new InvalidOperationException(
                    $"{written.Count} row(s) of {typeof(TRow).Name} were still behind their records after {MaxAttempts} attempts to write them.",
                    lastFailure));
                return rebuilt.Count;
            }
            toCheck = written;

            async Task StagedAsync(Guid id)
            {
                written.Add(id);
                if (attempt <= MaxAttempts && ++staged >= RowsPerSave[attempt - 1])
                    await SaveStagedAsync();
            }

            async Task SaveStagedAsync()
            {
                if (staged == 0)
                    return;
                try
                {
                    await _db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    // Nothing of this save was written. Its rows are looked at again with the ones that were.
                    lastFailure = ex;
                }
                finally
                {
                    _db.DetachAllTracked();
                    staged = 0;
                }
            }
        }
    }

    /// <summary>
    /// The same for the names' match keys. A name's keys are one set, which its projection writes whole
    /// (<see cref="NameMatchKeyReadModelSync"/>): a set that differs from the name's is replaced, and the sets of the other
    /// names are left alone. There is one look here: the rebuild's last step looks again at each name that was saved since
    /// its keys were made, and at each whose keys a failed save left unwritten.
    /// </summary>
    /// <returns>
    /// The revision each name had when its keys were made from it, for the names whose keys are those now, and how many keys
    /// the names make.
    /// </returns>
    private async Task<(IReadOnlyDictionary<Guid, RecordRevision> Settled, int Keys)> RebuildMatchKeysAsync(
        Guid jid, CancellationToken cancellationToken)
    {
        var types = await NameMatchKeyLoader.TypesAsync(_db, jid, cancellationToken);
        // The keys before the names, and not tracked, as in RebuildRowsAsync.
        var present = (await InJurisdiction(_db.NameMatchKeyReadModels, jid).AsNoTracking().ToListAsync(cancellationToken))
            .ToLookup(k => k.NameId);
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jid)
            .WithMatchDetail()
            .ToListAsync(cancellationToken);
        var settled = names.ToDictionary(n => n.Id, n => new RecordRevision(n.Version, n.ContentVersion));
        var rebuilt = names.Where(n => !n.IsRetired).ToDictionary(n => n.Id, n => NameMatchKeyReadModel.KeysFor(n, types));

        var staged = new List<Guid>();
        var stagedKeys = 0;
        foreach (var nameId in rebuilt.Keys.Union(present.Select(set => set.Key)))
        {
            // A name that is deleted, merged away or gone has no keys.
            var keys = rebuilt.GetValueOrDefault(nameId, []);
            List<NameMatchKeyReadModel> old = [.. present[nameId]];
            if (NameMatchKeyReadModelSync.SameKeys(old, keys))
                continue;
            _db.NameMatchKeyReadModels.RemoveRange(old);
            _db.NameMatchKeyReadModels.AddRange(keys);
            staged.Add(nameId);
            stagedKeys += old.Count + keys.Count;
            if (stagedKeys >= RowsPerSave[0])
                await SaveStagedAsync();
        }
        await SaveStagedAsync();

        // A name deleted or merged away since it was read above may be among those just given keys, and its own
        // projection, which ran before that, found none to remove. (InJurisdiction switches the filters off for the
        // whole query, so the names' own is spelled out.)
        await InJurisdiction(_db.NameMatchKeyReadModels, jid)
            .Where(k => !_db.Names.Any(n => n.Id == k.NameId && !n.IsDeleted && n.MergedIntoNameId == null))
            .ExecuteDeleteAsync(cancellationToken);
        return (settled, rebuilt.Values.Sum(keys => keys.Count));

        async Task SaveStagedAsync()
        {
            if (staged.Count == 0)
                return;
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // A projection wrote one of these names' keys meanwhile, and nothing of this save was written: the last
                // step writes each name's.
                foreach (var nameId in staged)
                    settled.Remove(nameId);
            }
            finally
            {
                _db.DetachAllTracked();
                staged.Clear();
                stagedKeys = 0;
            }
        }
    }

    private static IQueryable<TRow> InJurisdiction<TRow>(DbSet<TRow> rows, Guid jurisdictionId) where TRow : class =>
        rows.IgnoreQueryFilters().Where(row => EF.Property<Guid>(row, "JurisdictionId") == jurisdictionId);
}
