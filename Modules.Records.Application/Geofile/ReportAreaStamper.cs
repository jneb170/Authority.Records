using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// The layers one agency's reports are stamped by (roadmap 1.12, D19): each that has had a version in force by the agency's today, with all of
/// its versions but the drafts, since a report goes by the one for its own day. A layer whose first version is dated ahead begins on that day.
/// </summary>
/// <param name="Today">The agency's.</param>
internal sealed record AgencyAreaLayers(Guid AgencyId, TimeZoneInfo TimeZone, DateOnly Today, IReadOnlyList<IReadOnlyList<AreaLayerVersion>> Layers)
{
    public static async Task<AgencyAreaLayers> ReadAsync(IApplicationDbContext db, Guid agencyId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var versions = await db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(v => v.AgencyId == agencyId && v.Status != AreaVersionStatuses.Draft)
            .ToListAsync(cancellationToken);
        // Most agencies have none, and every save of a report asks.
        return versions.Count == 0
            ? new(agencyId, TimeZoneInfo.Utc, DateOnly.FromDateTime(nowUtc), [])
            : await OfAsync(db, agencyId, versions, nowUtc, cancellationToken);
    }

    /// <param name="versions">Every version of the agency's but the drafts.</param>
    public static async Task<AgencyAreaLayers> OfAsync(
        IApplicationDbContext db, Guid agencyId, IEnumerable<AreaLayerVersion> versions, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var today = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(nowUtc, zone));
        return new(agencyId, zone, today,
            versions.GroupBy(v => v.LayerId).Select(l => l.ToList()).Where(l => AreaLayerVersion.InForceOn(l, today) is not null).ToList());
    }
}

/// <summary>
/// Gives reports their areas (roadmap 1.12, D19): it reads what they are stamped with and where their locations are, and stages the stamps that
/// are missing or no longer stand. The one writer of them, used by the save of a report, by the background job and by a re-derive. Its caller
/// holds the reports against each other's writes and saves (<see cref="IApplicationDbContext.SaveReportAreasAsync"/>).
/// </summary>
/// <remarks>
/// It decides and shows nothing, so it reads past the agency's filter, by the ids it is given. Of a location it reads what
/// <see cref="AreaPlace"/> holds: never a name of the place, so no area gives one away.
/// </remarks>
internal sealed class ReportAreaStamper(IApplicationDbContext db, DateTime nowUtc)
{
    // Each keeps the shapes it has read, so a stamper is let go with the work it was made for.
    private readonly Dictionary<Guid, AreaPlacer> _placers = [];
    private readonly Dictionary<(Guid VersionId, string Code), string> _names = [];

    private sealed record DueReport(StampedReport Report, ReportAreaStamp? Stamp, AreaLayerVersion Version);

    /// <summary>Which of the reports have a stamp missing in one of the layers, or one that no longer stands.</summary>
    public async Task<IReadOnlyList<StampedReport>> DueAsync(
        IReadOnlyList<StampedReport> reports, IReadOnlyList<IReadOnlyList<AreaLayerVersion>> layers, CancellationToken cancellationToken)
    {
        var due = await DueAsync(reports, layers, await PlacesAsync(reports, cancellationToken), tracked: false, cancellationToken);
        return due.Select(d => d.Report).Distinct().ToList();
    }

    /// <summary>Stages each stamp that is due. Returns how many there were.</summary>
    public async Task<int> StageAsync(
        IReadOnlyList<StampedReport> reports, IReadOnlyList<IReadOnlyList<AreaLayerVersion>> layers, CancellationToken cancellationToken)
    {
        var places = await PlacesAsync(reports, cancellationToken);
        var due = await DueAsync(reports, layers, places, tracked: true, cancellationToken);
        foreach (var (report, stamp, version, placement, name) in await PlaceAsync(due, places, cancellationToken))
        {
            var locationVersion = PlaceOf(report, places)?.ContentVersion;
            if (stamp is null)
                db.ReportAreaStamps.Add(new(report, version, locationVersion, placement, name, nowUtc));
            else
                stamp.Place(report, version, locationVersion, placement, name, nowUtc);
        }
        return due.Count;
    }

    /// <summary>
    /// Stages the reports' stamps in one layer by the versions for their days as they are now (D22), each that changes with what it said
    /// before. One missing is left to the job that stamps reports. Returns how many changed.
    /// </summary>
    public async Task<int> StageRederivedAsync(
        IReadOnlyList<StampedReport> reports, IReadOnlyList<AreaLayerVersion> layer, Guid runId, CancellationToken cancellationToken)
    {
        var places = await PlacesAsync(reports, cancellationToken);
        var stamps = await StampsAsync(reports, [layer[0].LayerId], tracked: true, cancellationToken);
        var all = reports
            .Where(r => stamps.ContainsKey((r.OwnerType, r.OwnerId, layer[0].LayerId)))
            .Select(r => new DueReport(r, stamps[(r.OwnerType, r.OwnerId, layer[0].LayerId)], AreaLayerVersion.ForReportOn(layer, r.EventDate)!))
            .ToList();
        var changed = 0;
        foreach (var (report, stamp, version, placement, name) in await PlaceAsync(all, places, cancellationToken))
        {
            if (!stamp!.Says(version, placement))
            {
                db.ReportAreaStampHistory.Add(new(stamp, runId, nowUtc));
                changed++;
            }
            else if (ReportAreaStamp.Due(stamp, report, PlaceOf(report, places)?.ContentVersion, layer) is null)
                continue;
            stamp.Place(report, version, PlaceOf(report, places)?.ContentVersion, placement, name, nowUtc);
        }
        return changed;
    }

    private async Task<List<DueReport>> DueAsync(
        IReadOnlyList<StampedReport> reports, IReadOnlyList<IReadOnlyList<AreaLayerVersion>> layers, Dictionary<Guid, AreaPlace> places, bool tracked,
        CancellationToken cancellationToken)
    {
        var stamps = await StampsAsync(reports, layers.Select(l => l[0].LayerId).ToList(), tracked, cancellationToken);
        return
        [
            .. from layer in layers
               from report in reports
               let stamp = stamps.GetValueOrDefault((report.OwnerType, report.OwnerId, layer[0].LayerId))
               let version = ReportAreaStamp.Due(stamp, report, PlaceOf(report, places)?.ContentVersion, layer)
               where version is not null
               select new DueReport(report, stamp, version),
        ];
    }

    private async Task<Dictionary<(string, Guid, Guid), ReportAreaStamp>> StampsAsync(
        IReadOnlyList<StampedReport> reports, IReadOnlyList<Guid> layerIds, bool tracked, CancellationToken cancellationToken)
    {
        var ids = reports.Select(r => r.OwnerId).ToList();
        return await db.ReportAreaStamps.IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsTracking(tracked ? QueryTrackingBehavior.TrackAll : QueryTrackingBehavior.NoTracking)
            .Where(s => ids.Contains(s.OwnerId) && layerIds.Contains(s.LayerId))
            .ToDictionaryAsync(s => (s.OwnerType, s.OwnerId, s.LayerId), cancellationToken);
    }

    /// <summary>The reports' locations, the deleted ones too: a report keeps the one it names.</summary>
    private async Task<Dictionary<Guid, AreaPlace>> PlacesAsync(IReadOnlyList<StampedReport> reports, CancellationToken cancellationToken)
    {
        var ids = reports.Select(r => r.LocationId).OfType<Guid>().Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
                .Where(l => ids.Contains(l.Id)).Select(AreaPlace.OfLocation).ToDictionaryAsync(p => p.LocationId, cancellationToken);
    }

    private static AreaPlace? PlaceOf(StampedReport report, Dictionary<Guid, AreaPlace> places) =>
        report.LocationId is { } id ? places.GetValueOrDefault(id) : null;

    /// <summary>Where each is by its version, one version at a time. A report with no location has no coordinates, so that rows by area add up (D19).</summary>
    private async Task<List<(StampedReport Report, ReportAreaStamp? Stamp, AreaLayerVersion Version, AreaPlacement Placement, string? AreaName)>> PlaceAsync(
        IReadOnlyList<DueReport> due, Dictionary<Guid, AreaPlace> places, CancellationToken cancellationToken)
    {
        var placed = new List<(StampedReport, ReportAreaStamp?, AreaLayerVersion, AreaPlacement, string?)>(due.Count);
        foreach (var byVersion in due.GroupBy(d => d.Version.Id))
        {
            var version = byVersion.First().Version;
            if (!_placers.TryGetValue(version.Id, out var placer))
                _placers[version.Id] = placer = new(db, version);
            var here = byVersion.Select(d => PlaceOf(d.Report, places)).OfType<AreaPlace>().Distinct().ToList();
            var placements = here.Count == 0
                ? []
                : here.Zip(await placer.PlaceAsync(here, cancellationToken)).ToDictionary(p => p.First.LocationId, p => p.Second);
            await ReadNamesAsync(version.Id, placements.Values, cancellationToken);
            foreach (var (report, stamp, _) in byVersion)
            {
                var placement = report.LocationId is { } id && placements.TryGetValue(id, out var found) ? found : AreaPlacement.NoCoordinates;
                placed.Add((report, stamp, version, placement, placement.AreaCode is { } code ? _names.GetValueOrDefault((version.Id, code)) : null));
            }
        }
        return placed;
    }

    private async Task ReadNamesAsync(Guid versionId, IEnumerable<AreaPlacement> placements, CancellationToken cancellationToken)
    {
        var codes = placements.Select(p => p.AreaCode).OfType<string>().Distinct().Where(c => !_names.ContainsKey((versionId, c))).ToList();
        if (codes.Count == 0)
            return;
        foreach (var area in await db.Areas.IgnoreQueryFilters([QueryFilterNames.Agency])
                     .Where(a => a.VersionId == versionId && codes.Contains(a.Code)).Select(a => new { a.Code, a.Name }).ToListAsync(cancellationToken))
            _names[(versionId, area.Code)] = area.Name;
    }
}

/// <summary>
/// The step by which the save of a report gives it its areas (roadmap 1.12, D19): in the save's own transaction, after the report is written.
/// </summary>
public static class SavedReportAreas
{
    /// <summary>Whether one of the agencies has boundaries to place a report by: most have none, and their saves do no more than ask.</summary>
    public static Task<bool> AnyLayerAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken) =>
        db.AreaLayerVersions.IgnoreQueryFilters([QueryFilterNames.Agency])
            .AnyAsync(v => agencyIds.Contains(v.AgencyId) && v.Status != AreaVersionStatuses.Draft, cancellationToken);

    /// <summary>Stages the areas of an agency's saved reports. Returns how many it staged.</summary>
    public static async Task<int> StageAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        // The saving user need not see the report they just saved.
        using var system = SystemAccess.Begin();
        var layers = await AgencyAreaLayers.ReadAsync(db, agencyId, nowUtc, cancellationToken);
        return layers.Layers.Count == 0
            ? 0
            : await new ReportAreaStamper(db, nowUtc).StageAsync(
                await ReportsToStamp.ReadAgainAsync(db, reports, layers.TimeZone, cancellationToken), layers.Layers, cancellationToken);
    }
}
