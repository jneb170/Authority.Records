using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// The part of <see cref="AreaWork"/> that gives one agency's reports their areas of one layer (roadmap 1.12): those there were before the layer
/// (D21), those whose location moved (D19), those an older program saved without, and those a re-derive is asked for (D22). What the save of a
/// report does for its own, this does for all of them, by the same code.
/// </summary>
/// <param name="layerId">One of <paramref name="agency"/>'s layers in use.</param>
internal sealed class ReportStampWork(IApplicationDbContext db, AgencyAreaLayers agency, Guid layerId, DateTime nowUtc)
{
    /// <summary>So many reports are held and written at once: a save that moves one of them waits for that long.</summary>
    private const int AtOnce = 100;

    private readonly ReportAreaStamper _stamper = new(db, nowUtc);

    /// <summary>
    /// How many reports were left out because a court order held them at that moment. It may keep them, so what was to be done is not done until
    /// they were come to again.
    /// </summary>
    public int LeftOut { get; private set; }

    private IQueryable<ReportAreaStamp> Stamps => db.ReportAreaStamps.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(s => s.LayerId == layerId);

    /// <summary>
    /// Goes over every report of the agency and stamps each that has no area of the layer, or one that no longer stands. The first time it is
    /// recorded, with how many reports it went over; so if it was stopped before it was done, or left one out, it is recorded when it is.
    /// </summary>
    public async Task<int> StampAllAsync(CancellationToken cancellationToken)
    {
        await ForgetRemovedAsync(cancellationToken);
        var (reports, stamped) = (0, 0);
        foreach (var type in RestrictableRecordTypes.All)
        {
            for (long? after = long.MinValue; after is { } from;)
            {
                var page = await ReportsToStamp.PageAsync(db, type, agency.AgencyId, from, AreaWork.BatchSize, agency.TimeZone, cancellationToken);
                reports += page.Reports.Count;
                stamped += await StampAsync(await _stamper.DueAsync(page.Reports, layerId, cancellationToken), cancellationToken);
                after = page.Next;
            }
        }

        if (LeftOut == 0 && !await db.AreaStampRuns.IgnoreQueryFilters([QueryFilterNames.Agency]).AnyAsync(r => r.LayerId == layerId && r.IsFirst, cancellationToken))
        {
            var named = await db.AreaLayers.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstAsync(l => l.Id == layerId, cancellationToken);
            db.AreaStampRuns.Add(AreaStampRun.First(named, reports, nowUtc, DateTime.UtcNow));
            await db.SaveChangesAsync(cancellationToken);
            db.DetachAllTracked();
        }
        return stamped;
    }

    /// <summary>Stamps the reports at those of the locations that were saved since the reports were placed by them.</summary>
    public async Task<int> StampMovedAsync(IReadOnlyList<Guid> locationIds, CancellationToken cancellationToken)
    {
        var moved = await (
                from stamp in Stamps
                join location in db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]) on stamp.LocationId equals location.Id
                where locationIds.Contains(location.Id) && stamp.LocationVersion != location.ContentVersion
                select new { stamp.OwnerType, stamp.OwnerId })
            .ToListAsync(cancellationToken);
        return await SaveAsync(
            moved.ConvertAll(m => (m.OwnerType, m.OwnerId)), (reports, versions, token) => _stamper.StageAsync(reports, [versions], token), cancellationToken);
    }

    /// <summary>
    /// Carries out the re-derive that waits for the layer, if one was asked for by <paramref name="byUtc"/>. Stopped before it was done, or
    /// having left a report out, it is begun again, and finds what it had changed already as it should be. Null when none waits.
    /// </summary>
    public async Task<int?> RederiveAsync(DateTime byUtc, CancellationToken cancellationToken)
    {
        var runs = db.AreaStampRuns.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(r => r.LayerId == layerId && r.CompletedAtUtc == null);
        if (await runs.AsNoTracking().FirstOrDefaultAsync(r => r.RequestedAtUtc <= byUtc, cancellationToken) is not { } waiting)
            return null;

        var reports = await Stamps.Where(s => s.EventDate >= waiting.FromDate && s.EventDate <= waiting.ToDate)
            .Select(s => new { s.OwnerType, s.OwnerId }).ToListAsync(cancellationToken);
        var changed = await SaveAsync(
            reports.ConvertAll(r => (r.OwnerType, r.OwnerId)),
            (there, versions, token) => _stamper.StageRederivedAsync(there, versions, waiting.Id, token), cancellationToken);
        if (LeftOut > 0)
            return changed;

        var run = await runs.FirstAsync(r => r.Id == waiting.Id, cancellationToken);
        run.Complete(
            await db.ReportAreaStampHistory.IgnoreQueryFilters([QueryFilterNames.Agency]).CountAsync(h => h.RunId == run.Id, cancellationToken), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        db.DetachAllTracked();
        return changed;
    }

    private Task<int> StampAsync(IReadOnlyList<StampedReport> due, CancellationToken cancellationToken) => SaveAsync(
        due.Select(r => (r.OwnerType, r.OwnerId)).ToList(), (reports, versions, token) => _stamper.StageAsync(reports, [versions], token), cancellationToken);

    /// <summary>
    /// Stages and saves the reports' areas, some at a time, each of them read again once it is held, and the layer's versions with them: what
    /// was read before may have changed since. Boundaries put in force while a pass goes on would else be missed for good, since a stamp
    /// never follows them of itself. The statistics' copy of each area (<see cref="ReportFactArea"/>) is queued with it, in the same save: no event
    /// of the report tells them that it changed. Returns how many areas were staged.
    /// </summary>
    private async Task<int> SaveAsync(
        IReadOnlyList<(string OwnerType, Guid OwnerId)> reports,
        Func<IReadOnlyList<StampedReport>, IReadOnlyList<AreaLayerVersion>, CancellationToken, Task<IReadOnlyList<StampedReport>>> stage,
        CancellationToken cancellationToken)
    {
        var staged = 0;
        foreach (var some in reports.Chunk(AtOnce))
        {
            IReadOnlyCollection<(string OwnerType, Guid OwnerId)> there = [];
            await db.SaveReportAreasAsync(some, async (held, token) =>
            {
                there = held;
                var placed = await stage(await ReportsToStamp.ReadAgainAsync(db, held, agency.TimeZone, token), await VersionsAsync(token), token);
                staged += placed.Count;
                // A field contact is in no statistics.
                foreach (var report in placed.Where(r => ReportFactRecordTypes.Records.Contains(r.OwnerType)))
                    db.ReportFactsQueue.Add(new(report.JurisdictionId, report.AgencyId, report.OwnerType, report.OwnerId, nowUtc));
            }, cancellationToken);
            db.DetachAllTracked();
            if (there.Count < some.Length)
                LeftOut += (await ReportsToStamp.ReadAgainAsync(db, some.Except(there).ToList(), agency.TimeZone, cancellationToken)).Count;
        }
        return staged;
    }

    /// <summary>Every version of the layer but the drafts, as they are now.</summary>
    private async Task<IReadOnlyList<AreaLayerVersion>> VersionsAsync(CancellationToken cancellationToken) =>
        await db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(v => v.LayerId == layerId && v.Status != AreaVersionStatuses.Draft).ToListAsync(cancellationToken);

    /// <summary>
    /// Deletes what is left of the areas of reports that are no longer there. A court order that removes a report removes them with it, but one
    /// carried out by an older program, after a rollback, did not know them, and would leave the place and day of a report nobody may know of.
    /// </summary>
    private async Task ForgetRemovedAsync(CancellationToken cancellationToken)
    {
        await Forget(RestrictableRecordTypes.Incident, db.Incidents.Select(i => i.Id));
        await Forget(RestrictableRecordTypes.Arrest, db.Arrests.Select(a => a.Id));
        await Forget(RestrictableRecordTypes.Citation, db.Citations.Select(c => c.Id));
        await Forget(RestrictableRecordTypes.FieldContact, db.FieldContacts.Select(c => c.Id));

        async Task Forget(string type, IQueryable<Guid> reports)
        {
            // Over the whole of each query, the reports in it too: a deleted report is still there.
            string[] every = [QueryFilterNames.SoftDelete, QueryFilterNames.Agency];
            await db.ReportAreaStampHistory.IgnoreQueryFilters(every)
                .Where(h => h.LayerId == layerId && h.OwnerType == type && !reports.Any(id => id == h.OwnerId)).ExecuteDeleteAsync(cancellationToken);
            await db.ReportAreaStamps.IgnoreQueryFilters(every)
                .Where(s => s.LayerId == layerId && s.OwnerType == type && !reports.Any(id => id == s.OwnerId)).ExecuteDeleteAsync(cancellationToken);
        }
    }
}
