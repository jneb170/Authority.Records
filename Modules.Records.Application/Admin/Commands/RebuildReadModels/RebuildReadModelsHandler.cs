using System.Collections.Concurrent;
using System.Diagnostics;
using MediatR;
using Microsoft.EntityFrameworkCore;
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

namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

public sealed class RebuildReadModelsHandler
    : IRequestHandler<RebuildReadModelsCommand, RebuildReadModelsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    private readonly IRecordRestrictionMaintenance? _restrictions;

    public RebuildReadModelsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IRecordRestrictionMaintenance? restrictions = null)
    {
        _db             = db;
        _tenantProvider = tenantProvider;
        _restrictions   = restrictions;
    }

    /// <summary>The code of the refusal when a rebuild of the jurisdiction is already running.</summary>
    public const string AlreadyRunningCode = "read-models.rebuild.running";

    // One rebuild per jurisdiction at a time: it clears each table before refilling it, so two at once would clear
    // each other's rows. The app runs as one process, so a process-wide set is the whole guard. Each entry completes
    // when its rebuild ends, so a reader can wait for it (WhenIdleAsync).
    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> Running = new();

    // How many rebuilds of each jurisdiction have started since the process did, so a reader can tell that one began
    // while it read (StartedCount).
    private static readonly ConcurrentDictionary<Guid, long> Started = new();

    /// <summary>
    /// Completes when no rebuild of the jurisdiction is running: at once when none is. A search waits for it (roadmap
    /// 1.14, A6), because the rebuild deletes and re-adds the read models outside a transaction, and a search in
    /// between would answer "nothing found".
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

        // ── 1. Clear all read model rows for this jurisdiction ──────────────
        await _db.NameReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.ArrestReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.CitationReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.FieldContactReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentArrestLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentCitationLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.MugshotLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.MugshotReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.CaseReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.NameMatchKeyReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.InvolvementReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        // ── 2. Rebuild Names (global filter excludes soft-deleted) ───────────
        // With the aliases, dates of birth, identifiers and addresses the match keys are built from.
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jid)
            .WithMatchDetail()
            .ToListAsync(cancellationToken);

        // The photo each name's and arrest's lists show, from the mugshot links and mugshots as they stand, as the
        // projections take it (MugshotPreviews).
        var mugshots = await _db.Mugshots
            .AsNoTracking()
            .Where(m => m.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var mugshotLinks = await _db.MugshotLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var primaryMugshotUrls = MugshotPreviews.PrimaryUrls(mugshotLinks, mugshots,
            await SealedMugshots.Ids(_db).ToHashSetAsync(cancellationToken));

        // The rows come from the mapping the projection writes them with (NameReadModel.From), so the two cannot drift.
        var nameReadModels = names
            .Select(n => NameReadModel.From(n, primaryMugshotUrls.GetValueOrDefault((MugshotOwnerTypes.Name, n.Id))))
            .ToList();

        await AddRebuiltRowsAsync(_db.NameReadModels, nameReadModels, row => row.Id, jid, cancellationToken);
        // A name deleted since the read above is among the rows just added, and its delete, delivered while the rows
        // were cleared, found no row to remove. A delete that commits after this finds the row and removes it itself.
        var deletedNames = _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.JurisdictionId == jid && n.IsDeleted)
            .Select(n => n.Id);
        await _db.NameReadModels
            .Where(r => r.JurisdictionId == jid && deletedNames.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 2a. Rebuild name match keys (search before create) ───────────────
        var keyTypes = await NameMatchKeyLoader.TypesAsync(_db, jid, cancellationToken);
        var nameMatchKeys = names.Where(n => !n.IsRetired).SelectMany(n => NameMatchKeyReadModel.KeysFor(n, keyTypes)).ToList();
        // A name's keys are one set, written whole by its projection (NameMatchKeyProjectionHandler) from the name as
        // it stands, so a name a projection gave keys again since the clear keeps that set, and the rebuild's keys for
        // it (from its earlier read) are not added.
        await AddRebuiltRowsAsync(_db.NameMatchKeyReadModels, nameMatchKeys, key => key.NameId, jid, cancellationToken,
            keyColumn: nameof(NameMatchKeyReadModel.NameId));
        // As for the name rows above: a name deleted or merged away since the read has no keys.
        var namesWithoutKeys = _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.JurisdictionId == jid && (n.IsDeleted || n.MergedIntoNameId != null))
            .Select(n => n.Id);
        await _db.NameMatchKeyReadModels
            .Where(k => k.JurisdictionId == jid && namesWithoutKeys.Contains(k.NameId))
            .ExecuteDeleteAsync(cancellationToken);
        // (A name renamed while these keys were added is settled at the end of the rebuild, step 13.)
        // The keys were cleared and rebuilt (new kinds of key included after an upgrade), and a
        // scan running meanwhile saw them part-built, so the next duplicate scan looks at every name.
        await NameDuplicateScanRequests.RequestFullScanAsync(_db, jid, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 3. Rebuild Arrests ───────────────────────────────────────────────
        // The rebuild clears every agency's read models for the jurisdiction above, so it must
        // reload every agency's aggregates too, even when a signed-in user triggered it (#118).
        var arrests = await _db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(a => a.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var arrestReadModels = arrests
            .Select(a => ArrestReadModel.From(a, primaryMugshotUrls.GetValueOrDefault((MugshotOwnerTypes.Arrest, a.Id))))
            .ToList();

        await AddRebuiltRowsAsync(_db.ArrestReadModels, arrestReadModels, row => row.Id, jid, cancellationToken);
        // As for the names: an arrest deleted since the read above has no row.
        var deletedArrests = _db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(a => a.JurisdictionId == jid && a.IsDeleted)
            .Select(a => a.Id);
        await _db.ArrestReadModels
            .Where(r => r.JurisdictionId == jid && deletedArrests.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 4. Rebuild Citations ─────────────────────────────────────────────
        var citations = await _db.Citations
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationReadModels = citations.Select(CitationReadModel.From).ToList();

        await AddRebuiltRowsAsync(_db.CitationReadModels, citationReadModels, row => row.Id, jid, cancellationToken);
        // As for the names: a citation deleted since the read above has no row.
        var deletedCitations = _db.Citations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(c => c.JurisdictionId == jid && c.IsDeleted)
            .Select(c => c.Id);
        await _db.CitationReadModels
            .Where(r => r.JurisdictionId == jid && deletedCitations.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 5. Rebuild Incidents (include soft-deleted — they stay in read model as IsDeleted=true) ──
        var incidents = await _db.AllIncidentsWithDeleted
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        // Pre-compute the counts of live arrests and citations per incident: a deleted one keeps its link but is not
        // counted (roadmap 1.3, D30), nor a sealed one (3.3 D25), as the projection counts them.
        var arrestCountByIncident = await LiveIncidentLinks.CountByIncidentAsync(
            LiveIncidentLinks.CountedArrests(_db).Where(l => l.JurisdictionId == jid).Select(l => l.IncidentId), cancellationToken);

        var citationCountByIncident = await LiveIncidentLinks.CountByIncidentAsync(
            LiveIncidentLinks.CountedCitations(_db).Where(l => l.JurisdictionId == jid).Select(l => l.IncidentId), cancellationToken);

        var incidentReadModels = incidents
            .Select(i => IncidentReadModel.From(
                i,
                arrestCountByIncident.GetValueOrDefault(i.Id),
                citationCountByIncident.GetValueOrDefault(i.Id)))
            .ToList();

        await AddRebuiltRowsAsync(_db.IncidentReadModels, incidentReadModels, row => row.Id, jid, cancellationToken);

        // ── 5b. Rebuild Cases (every agency's, like the incidents they hang off) ──
        var cases = await _db.Cases
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var incidentById = await CaseIncident.ReadForCasesAsync(_db, jid, cancellationToken);
        var progressByCase = await CaseActivityClock.ReadAsync(_db, cases, jid, cancellationToken);
        var filingByCase = await CaseFilingClock.ReadAsync(_db, cases, jid, cancellationToken);
        var caseReadModels = cases
            .Select(c => CaseReadModel.From(
                c,
                incidentById.GetValueOrDefault(c.IncidentId),
                (progressByCase.GetValueOrDefault(c.Id) ?? CaseProgress.None) with
                {
                    Filing = filingByCase.GetValueOrDefault(c.Id) ?? CaseFilingState.None,
                }))
            .ToList();

        await AddRebuiltRowsAsync(_db.CaseReadModels, caseReadModels, row => row.Id, jid, cancellationToken);

        // ── 6. Rebuild Arrest Links ──────────────────────────────────────────
        var arrestLinks = await _db.IncidentArrestLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var incidentLookup = incidentReadModels.ToDictionary(r => r.Id);

        // The rows come from the mapping the projection writes them with (IncidentArrestLinkReadModel.From).
        var arrestLinkReadModels = arrestLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentArrestLinkReadModel.From(l, inc?.RecordNumber ?? 0, inc?.IncidentNum ?? string.Empty);
        }).ToList();

        await AddRebuiltRowsAsync(_db.IncidentArrestLinkReadModels, arrestLinkReadModels, row => row.Id, jid, cancellationToken);
        // As for the names: a link removed since the read above is among the rows just added, and its unlink, delivered
        // while the rows were cleared, found no row to remove. An unlink that commits after this finds the row and
        // removes it itself. A link is removed from its table when it is unlinked, so its row is one with no link.
        var arrestLinkIds = _db.IncidentArrestLinks
            .Where(l => l.JurisdictionId == jid)
            .Select(l => l.Id);
        await _db.IncidentArrestLinkReadModels
            .Where(r => r.JurisdictionId == jid && !arrestLinkIds.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 7. Rebuild Citation Links ────────────────────────────────────────
        var citationLinks = await _db.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationLinkReadModels = citationLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentCitationLinkReadModel.From(l, inc?.RecordNumber ?? 0, inc?.IncidentNum ?? string.Empty);
        }).ToList();

        await AddRebuiltRowsAsync(_db.IncidentCitationLinkReadModels, citationLinkReadModels, row => row.Id, jid, cancellationToken);
        // As for the arrest links: a link removed since the read above has no row.
        var citationLinkIds = _db.IncidentCitationLinks
            .Where(l => l.JurisdictionId == jid)
            .Select(l => l.Id);
        await _db.IncidentCitationLinkReadModels
            .Where(r => r.JurisdictionId == jid && !citationLinkIds.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 8. Rebuild Mugshots ────────────────────────────────────────────────
        // Read again: the ones read at the start, for the names' and arrests' photos, are the oldest data the rebuild
        // has by now, and a photo moved, unlinked or made primary since must not be written back as it was.
        mugshots = await _db.Mugshots
            .AsNoTracking()
            .Where(m => m.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        mugshotLinks = await _db.MugshotLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var mugshotReadModels = mugshots.Select(MugshotReadModel.From).ToList();

        await AddRebuiltRowsAsync(_db.MugshotReadModels, mugshotReadModels, row => row.Id, jid, cancellationToken);
        // As for the names: a photo deleted since the read above has no row.
        var deletedMugshots = _db.Mugshots
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(m => m.JurisdictionId == jid && m.IsDeleted)
            .Select(m => m.Id);
        await _db.MugshotReadModels
            .Where(r => r.JurisdictionId == jid && deletedMugshots.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 9. Rebuild Mugshot Links ──────────────────────────────────────────
        var mugshotLinkReadModels = mugshotLinks.Select(MugshotLinkReadModel.From).ToList();

        await AddRebuiltRowsAsync(_db.MugshotLinkReadModels, mugshotLinkReadModels, row => row.Id, jid, cancellationToken);
        // As for the arrest links: a photo unlinked since the read above has no link row.
        var mugshotLinkIds = _db.MugshotLinks
            .Where(l => l.JurisdictionId == jid)
            .Select(l => l.Id);
        await _db.MugshotLinkReadModels
            .Where(r => r.JurisdictionId == jid && !mugshotLinkIds.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 10. Rebuild involvements (every index, every agency) ─────────────
        // Unlinked involvements are soft-deleted and stay out of the read model.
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

        var involvementReadModels = nameInvolvements.Cast<InvolvementLink>()
            .Concat(locationInvolvements)
            .Concat(propertyInvolvements)
            .Concat(vehicleInvolvements)
            .Select(InvolvementReadModel.From)
            .ToList();

        await AddRebuiltRowsAsync(_db.InvolvementReadModels, involvementReadModels, row => row.Id, jid, cancellationToken);
        // As for the names: an involvement unlinked since the read above is among the rows just added, and its unlink,
        // delivered while the rows were cleared, found no row to remove. An unlinked involvement is kept, marked
        // deleted, in its own table.
        var unlinkedNameInvolvements = _db.NameInvolvements
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.JurisdictionId == jid && x.IsDeleted)
            .Select(x => x.Id);
        var unlinkedLocationInvolvements = _db.LocationInvolvements
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.JurisdictionId == jid && x.IsDeleted)
            .Select(x => x.Id);
        var unlinkedPropertyInvolvements = _db.PropertyInvolvements
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.JurisdictionId == jid && x.IsDeleted)
            .Select(x => x.Id);
        var unlinkedVehicleInvolvements = _db.VehicleInvolvements
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(x => x.JurisdictionId == jid && x.IsDeleted)
            .Select(x => x.Id);
        await _db.InvolvementReadModels
            .Where(r => r.JurisdictionId == jid
                && (unlinkedNameInvolvements.Contains(r.Id) || unlinkedLocationInvolvements.Contains(r.Id)
                    || unlinkedPropertyInvolvements.Contains(r.Id) || unlinkedVehicleInvolvements.Contains(r.Id)))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 11. Rebuild the property index (every agency's items) ────────────
        // Agency filter off: an item that cannot be told apart is its agency's only (roadmap 1.10,
        // D6), and the rebuild must keep every agency's. Deleted items have no row.
        await _db.PropertyItemReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);
        var propertyItems = await _db.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        await AddRebuiltRowsAsync(_db.PropertyItemReadModels, propertyItems.Select(PropertyItemReadModel.From).ToList(), row => row.Id, jid, cancellationToken);
        // As for the names: an item deleted since the read above has no row.
        var deletedPropertyItems = _db.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(p => p.JurisdictionId == jid && p.IsDeleted)
            .Select(p => p.Id);
        await _db.PropertyItemReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid && deletedPropertyItems.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 12. Rebuild the vehicle index (every agency's vehicles) ──────────
        // Agency filter off: an unidentified vehicle is its agency's only (roadmap 1.9, D1), and the rebuild
        // must keep every agency's. Deleted vehicles have no row.
        await _db.VehicleReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);
        var vehicles = await _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Include(v => v.Plates)
            .Where(v => v.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        await AddRebuiltRowsAsync(_db.VehicleReadModels, vehicles.Select(VehicleReadModel.From).ToList(), row => row.Id, jid, cancellationToken);
        // As for the names: a vehicle deleted since the read above has no row.
        var deletedVehicles = _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(v => v.JurisdictionId == jid && v.IsDeleted)
            .Select(v => v.Id);
        await _db.VehicleReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid && deletedVehicles.Contains(r.Id))
            .ExecuteDeleteAsync(cancellationToken);

        // ── 12a. Rebuild field contacts (every agency's) ─────────────────────
        // Deleted ones included, as for the incidents: their row stays, flagged IsDeleted (roadmap 1.17, D17, D19). One that was disposed of
        // has no row (D20), and the Disposed filter leaves it out.
        var fieldContacts = await _db.FieldContacts
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        await AddRebuiltRowsAsync(_db.FieldContactReadModels, fieldContacts.Select(FieldContactReadModel.From).ToList(), row => row.Id, jid, cancellationToken);

        // ── 13. The match keys of names saved while the rebuild ran ──────────
        // Unlike a row, a set of keys is not told by one key: a projection that wrote a name's keys between step 2a's
        // check of which names have keys and its save, for a name renamed meanwhile, did not collide with the
        // rebuild's (the two sets share no surname form), and both were left. That projection found the name unmoved
        // and stopped, so the rebuild looks again itself: the keys of every name saved since it read them are written
        // from the name as it stands now. A save that commits after this finds one set and replaces it whole. Last,
        // so that a name that cannot be settled fails the rebuild with every type's rows in place, and only after
        // every other name has had its turn: one name that is being saved over and over does not leave the names
        // after it with two sets.
        var readRevisions = names.ToDictionary(n => n.Id, n => new RecordRevision(n.Version, n.ContentVersion));
        var revisionsNow = await _db.Names
            .Where(n => n.JurisdictionId == jid)
            .OrderBy(n => n.Id)
            .Select(n => new { n.Id, n.Version, n.ContentVersion })
            .ToListAsync(cancellationToken);
        var keysWrittenAgain = false;
        List<Exception>? unsettled = null;
        foreach (var now in revisionsNow)
        {
            if (readRevisions.TryGetValue(now.Id, out var read) && read == new RecordRevision(now.Version, now.ContentVersion))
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
                (unsettled ??= []).Add(ex);
            }
        }
        // A duplicate scan that ran since step 2a asked for a full one read the keys this step has just replaced, and
        // a pair it queued from them would stay queued, so the next scan looks at every name once more. Not for a
        // name whose keys were right already (one that was only locked, say).
        if (keysWrittenAgain)
            await NameDuplicateScanRequests.RequestFullScanNowAsync(_db, jid, cancellationToken);
        if (unsettled is not null)
            throw new InvalidOperationException(
                $"The read models are rebuilt, but the match keys of {unsettled.Count} name(s) could not be settled: each " +
                "was saved during every attempt to write its keys. Run the rebuild again.",
                new AggregateException(unsettled));

        // Restrictions and access grants are recomputed from the records too (roadmap 1.3, D14).
        if (_restrictions is not null)
            await _restrictions.RecomputeAsync(jid, cancellationToken);

        sw.Stop();
        return new RebuildReadModelsResult(
            NamesRebuilt:          nameReadModels.Count,
            ArrestsRebuilt:        arrestReadModels.Count,
            CitationsRebuilt:      citationReadModels.Count,
            IncidentsRebuilt:      incidentReadModels.Count,
            ArrestLinksRebuilt:    arrestLinkReadModels.Count,
            CitationLinksRebuilt:  citationLinkReadModels.Count,
            MugshotsRebuilt:       mugshotReadModels.Count,
            MugshotLinksRebuilt:   mugshotLinkReadModels.Count,
            CasesRebuilt:          caseReadModels.Count,
            InvolvementsRebuilt:   involvementReadModels.Count,
            NameMatchKeysRebuilt:  nameMatchKeys.Count,
            PropertyItemsRebuilt:  propertyItems.Count,
            VehiclesRebuilt:       vehicles.Count,
            FieldContactsRebuilt:  fieldContacts.Count,
            Elapsed:               sw.Elapsed);
    }

    /// <summary>How many times a type's rows are added before the rebuild gives up on them.</summary>
    private const int MaxAddAttempts = 3;

    /// <summary>
    /// Writes a name's match keys from the name as it stands, and does not leave before a sync of them has finished
    /// with the name unmoved. A sync gives up when the name was saved during each of its attempts, and by then it has
    /// written keys older than the name: a projection leaves that to the outbox, which delivers its event again, but
    /// the rebuild has no event, so it runs the sync again itself (up to <see cref="MaxAddAttempts"/> times, each of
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
            catch (NameMatchKeysUnsettledException) when (round < MaxAddAttempts)
            {
                // The name moved during every attempt of this round, and an attempt that found other keys than the
                // name's wrote them. Again, from the name as it stands now.
                wrote = true;
            }
            catch (DbUpdateException) when (round < MaxAddAttempts)
            {
                // Its last attempt lost to another writer of the set and wrote nothing, but an earlier attempt of
                // the round may have written. Again.
                wrote = true;
            }
        }
    }

    /// <summary>
    /// Adds a type's rebuilt rows. The projections keep running while the rebuild does, so an event delivered after the
    /// rows were cleared above may have added one of them again. The rebuild first reads which of its rows are present
    /// again, keeps those, and adds the others; if a projection adds one between that read and the save, the save
    /// fails on its key, nothing of it is written, and the rebuild reads again (up to <see cref="MaxAddAttempts"/>
    /// times), rather than stop there and leave every type after this one empty until the next rebuild.
    /// <para>
    /// A present row is kept because it is at least as new as the rebuild's: its projection wrote it after the rebuild
    /// cleared the rows, from the record, the link or the source tables as they stood then, and looked again after
    /// writing it (<c>RecordReadModelSync</c>). The rebuild's own row was made from what it read earlier.
    /// </para>
    /// </summary>
    /// <param name="keyOf">The value of <paramref name="keyColumn"/> on a rebuilt row.</param>
    /// <param name="keyColumn">
    /// What a present row is told by: its <c>Id</c>, or for a set a projection writes whole (a name's match keys), the
    /// column naming the set's owner.
    /// </param>
    private async Task AddRebuiltRowsAsync<TRow>(
        DbSet<TRow> rows, IReadOnlyList<TRow> rebuilt, Func<TRow, Guid> keyOf, Guid jurisdictionId,
        CancellationToken cancellationToken, string keyColumn = "Id")
        where TRow : class
    {
        for (var attempt = 1; ; attempt++)
        {
            var present = (await InJurisdiction(rows, jurisdictionId)
                    .Select(row => EF.Property<Guid>(row, keyColumn))
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            var staged = rebuilt.Where(row => !present.Contains(keyOf(row))).ToList();
            rows.AddRange(staged);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt < MaxAddAttempts)
            {
                // Nothing of this save was written. Forget its rows and read again which are present.
                foreach (var row in staged)
                    _db.Detach(row);
            }
        }
    }

    private static IQueryable<TRow> InJurisdiction<TRow>(DbSet<TRow> rows, Guid jurisdictionId) where TRow : class =>
        rows.IgnoreQueryFilters().Where(row => EF.Property<Guid>(row, "JurisdictionId") == jurisdictionId);
}
