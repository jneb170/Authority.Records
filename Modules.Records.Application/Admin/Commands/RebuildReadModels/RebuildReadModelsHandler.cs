using System.Diagnostics;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Involvements.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

public sealed class RebuildReadModelsHandler
    : IRequestHandler<RebuildReadModelsCommand, RebuildReadModelsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public RebuildReadModelsHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db             = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<RebuildReadModelsResult> Handle(
        RebuildReadModelsCommand request,
        CancellationToken cancellationToken)
    {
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
        // With the aliases, dates of birth and identifiers the match keys are built from.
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
        var primaryMugshotUrls = MugshotPreviews.PrimaryUrls(mugshotLinks, mugshots);

        // The rows come from the mapping the projection writes them with (NameReadModel.From), so the two cannot drift.
        var nameReadModels = names
            .Select(n => NameReadModel.From(n, primaryMugshotUrls.GetValueOrDefault((MugshotOwnerTypes.Name, n.Id))))
            .ToList();

        await AddRebuiltRowsAsync(_db.NameReadModels, nameReadModels, row => row.Id, jid, cancellationToken);

        // ── 2a. Rebuild name match keys (search before create) ───────────────
        var stateIdTypeIds = await NameMatchKeyLoader.StateIdTypeIdsAsync(_db, jid, cancellationToken);
        var nameMatchKeys = names.Where(n => !n.IsRetired).SelectMany(n => NameMatchKeyReadModel.KeysFor(n, stateIdTypeIds)).ToList();
        // A name's keys are one set, written whole by its projection (NameMatchKeyProjectionHandler), so a name a
        // projection gave keys again since the clear keeps them, and the rebuild's for it are dropped.
        await AddRebuiltRowsAsync(_db.NameMatchKeyReadModels, nameMatchKeys, key => key.NameId, jid, cancellationToken,
            keyColumn: nameof(NameMatchKeyReadModel.NameId));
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

        // ── 4. Rebuild Citations ─────────────────────────────────────────────
        var citations = await _db.Citations
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationReadModels = citations.Select(CitationReadModel.From).ToList();

        await AddRebuiltRowsAsync(_db.CitationReadModels, citationReadModels, row => row.Id, jid, cancellationToken);

        // ── 5. Rebuild Incidents (include soft-deleted — they stay in read model as IsDeleted=true) ──
        var incidents = await _db.AllIncidentsWithDeleted
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        // Pre-compute arrest/citation link counts per incident
        var arrestCountByIncident = await _db.IncidentArrestLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .GroupBy(l => l.IncidentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var citationCountByIncident = await _db.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .GroupBy(l => l.IncidentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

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

        var arrestLinkReadModels = arrestLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentArrestLinkReadModel.Create(
                id:                    l.Id,
                jurisdictionId:        l.JurisdictionId,
                incidentId:            l.IncidentId,
                incidentRecordNumber:  inc?.RecordNumber ?? 0,
                incidentNum:           inc?.IncidentNum  ?? string.Empty,
                arrestId:              l.ArrestId,
                linkedAtUtc:           l.LinkedAtUtc);
        }).ToList();

        await AddRebuiltRowsAsync(_db.IncidentArrestLinkReadModels, arrestLinkReadModels, row => row.Id, jid, cancellationToken, replacePresent: true);

        // ── 7. Rebuild Citation Links ────────────────────────────────────────
        var citationLinks = await _db.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationLinkReadModels = citationLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentCitationLinkReadModel.Create(
                id:                    l.Id,
                jurisdictionId:        l.JurisdictionId,
                incidentId:            l.IncidentId,
                incidentRecordNumber:  inc?.RecordNumber ?? 0,
                incidentNum:           inc?.IncidentNum  ?? string.Empty,
                citationId:            l.CitationId,
                linkedAtUtc:           l.LinkedAtUtc);
        }).ToList();

        await AddRebuiltRowsAsync(_db.IncidentCitationLinkReadModels, citationLinkReadModels, row => row.Id, jid, cancellationToken, replacePresent: true);

        // ── 8. Rebuild Mugshots ────────────────────────────────────────────────
        var mugshotReadModels = mugshots.Select(m => MugshotReadModel.Create(
            m.Id,
            m.JurisdictionId,
            m.AgencyId,
            m.FileName,
            m.ContentType,
            m.FileSizeBytes,
            m.StoragePath,
            m.PublicUrl,
            m.CapturedAtUtc,
            m.CreatedBy,
            m.CreatedAt)).ToList();

        await AddRebuiltRowsAsync(_db.MugshotReadModels, mugshotReadModels, row => row.Id, jid, cancellationToken, replacePresent: true);

        // ── 9. Rebuild Mugshot Links ──────────────────────────────────────────
        var mugshotLinkReadModels = mugshotLinks.Select(l => MugshotLinkReadModel.Create(
            l.Id,
            l.JurisdictionId,
            l.MugshotId,
            l.OwnerType,
            l.OwnerId,
            l.IsPrimary,
            l.DisplayOrder,
            l.LinkedAtUtc)).ToList();

        await AddRebuiltRowsAsync(_db.MugshotLinkReadModels, mugshotLinkReadModels, row => row.Id, jid, cancellationToken, replacePresent: true);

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

        var involvementReadModels = nameInvolvements.Cast<InvolvementLink>()
            .Concat(locationInvolvements)
            .Concat(propertyInvolvements)
            .Select(InvolvementProjectionHandler.ToReadModel)
            .ToList();

        await AddRebuiltRowsAsync(_db.InvolvementReadModels, involvementReadModels, row => row.Id, jid, cancellationToken);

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
            Elapsed:               sw.Elapsed);
    }

    /// <summary>How many times a type's rows are added before the rebuild gives up on them.</summary>
    private const int MaxAddAttempts = 3;

    /// <summary>
    /// Adds a type's rebuilt rows. The projections keep running while the rebuild does, so an event delivered after the
    /// rows were cleared above may have added one of them again, and the rebuild's insert of it fails on its key. Rather
    /// than stop there, and leave every type after this one empty until the next rebuild, the rebuild then settles each
    /// such row and adds the others:
    /// <list type="bullet">
    /// <item>By default it keeps the row the projection added. That projection wrote it from the source tables as they
    /// stood when it ran, after the rebuild read them (a record's sync also checks it wrote the record's latest state,
    /// and the state-based projections without that check are corrected by the outbox's second delivery).</item>
    /// <item>With <paramref name="replacePresent"/>, for the projections that copy their event (the incident–arrest and
    /// incident–citation links, mugshots and mugshot links), it replaces that row with its own. An event's copy can be
    /// wrong for good: a link added while the incident rows were cleared names no incident number, and nothing later
    /// rewrites a link row that exists.</item>
    /// </list>
    /// </summary>
    /// <param name="keyOf">The value of <paramref name="keyColumn"/> on a rebuilt row.</param>
    /// <param name="keyColumn">
    /// What a row a projection added is told by: its <c>Id</c>, or for a set a projection writes whole (a name's match
    /// keys), the column naming the set's owner.
    /// </param>
    private async Task AddRebuiltRowsAsync<TRow>(
        DbSet<TRow> rows, IReadOnlyList<TRow> rebuilt, Func<TRow, Guid> keyOf, Guid jurisdictionId,
        CancellationToken cancellationToken, string keyColumn = "Id", bool replacePresent = false)
        where TRow : class
    {
        IReadOnlyList<TRow> adding = rebuilt;
        for (var attempt = 1; ; attempt++)
        {
            rows.AddRange(adding);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt < MaxAddAttempts)
            {
                // Nothing of this save was written. Forget its rows, then see which a projection has added since.
                foreach (var row in adding)
                    _db.Detach(row);
                var present = (await InJurisdiction(rows, jurisdictionId)
                        .Select(row => EF.Property<Guid>(row, keyColumn))
                        .Distinct()
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
                if (replacePresent)
                {
                    var replaced = rebuilt.Select(keyOf).Where(present.Contains).Distinct().ToList();
                    await InJurisdiction(rows, jurisdictionId)
                        .Where(row => replaced.Contains(EF.Property<Guid>(row, keyColumn)))
                        .ExecuteDeleteAsync(cancellationToken);
                    adding = rebuilt;
                }
                else
                {
                    adding = rebuilt.Where(row => !present.Contains(keyOf(row))).ToList();
                }
            }
        }
    }

    private static IQueryable<TRow> InJurisdiction<TRow>(DbSet<TRow> rows, Guid jurisdictionId) where TRow : class =>
        rows.IgnoreQueryFilters().Where(row => EF.Property<Guid>(row, "JurisdictionId") == jurisdictionId);
}
