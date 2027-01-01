using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Vehicles;

/// <summary>
/// D7: what another agency in the jurisdiction learns of a vehicle's status. An agency whose
/// <see cref="ConfigurationKeys.VehicleStatusNotice"/> lists a status is named, with that status, while its latest
/// entry on the vehicle (latest effective date, then latest recorded), not removed, has a listed status. Only the
/// status and the agency's name leave this class: never the entry's date, report, remarks or who recorded it. The
/// viewer's own agency is never named here (its entries are its own to read in the history), and an agency that lists
/// nothing never is. An entry learned from a report that a court sealed is passed over (roadmap 1.20; 3.3 D25), whoever looks: a seal
/// is closed to every other agency. The stolen check of record stays the NCIC and state files.
/// </summary>
internal static class VehicleStatusNotices
{
    /// <summary>The candidates with the notices other agencies let be known of them, for the viewer's agency (D7).</summary>
    public static async Task<IReadOnlyList<VehicleMatchCandidateDto>> WithNoticesAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IReadOnlyList<VehicleMatchCandidateDto> candidates,
        Guid viewerAgencyId,
        CancellationToken cancellationToken)
    {
        var notices = await ForVehiclesAsync(db, directory, candidates.Select(c => c.VehicleId).Distinct().ToList(), viewerAgencyId, cancellationToken);
        return notices.Count == 0
            ? candidates
            : candidates.Select(c => c with { StatusNotices = notices.GetValueOrDefault(c.VehicleId) ?? [] }).ToList();
    }

    /// <summary>The notices to show on each vehicle, for the viewer's agency; vehicles with none are left out.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<VehicleStatusNoticeDto>>> ForVehiclesAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IReadOnlyCollection<Guid> vehicleIds,
        Guid viewerAgencyId,
        CancellationToken cancellationToken)
    {
        var none = new Dictionary<Guid, IReadOnlyList<VehicleStatusNoticeDto>>();
        if (vehicleIds.Count == 0)
            return none;

        // Agencies that list any status. Settings are per agency but readable in the jurisdiction, and only there (its
        // filter stays on, as it does on the queries below): a choice stored in another one never speaks here.
        var settings = await AgencySettings.ReadEveryAgencyAsync(db, [ConfigurationKeys.VehicleStatusNotice], anyJurisdiction: false, cancellationToken);
        var listed = settings.AgencyIds
            .Where(a => a != viewerAgencyId)
            .Select(a => (AgencyId: a, Values: VehicleStatusValues.FromSetting(
                settings.For(a).Effective(ConfigurationKeys.VehicleStatusNotice), VehicleStatusValues.NoticeDefault)))
            .Where(c => c.Values.Count > 0)
            .ToDictionary(c => c.AgencyId, c => c.Values.ToHashSet(StringComparer.Ordinal));
        if (listed.Count == 0)
            return none;
        var agencies = listed.Keys.ToList();

        // Their entries on these vehicles. The agency filter is lifted for this one question; nothing but the agency, the
        // status and the vehicle leaves the query. One learned from a report that a court sealed is told to no other agency, nor is one whose report has gone since.
        var sealedRecords = SealedRecords.Ids(db);
        var entries = await db.VehicleStatusEntries.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(e => vehicleIds.Contains(e.VehicleId) && agencies.Contains(e.AgencyId) && e.RemovedAtUtc == null
                        && !e.IsFromSealedReport && (e.SourceOwnerId == null || !sealedRecords.Contains(e.SourceOwnerId.Value)))
            .Select(e => new { e.VehicleId, e.AgencyId, e.StatusId, e.EffectiveDate, e.RecordedAtUtc })
            .ToListAsync(cancellationToken);
        if (entries.Count == 0)
            return none;

        var latest = entries
            .GroupBy(e => (e.VehicleId, e.AgencyId))
            .Select(g => g.OrderByDescending(e => e.EffectiveDate).ThenByDescending(e => e.RecordedAtUtc).First())
            .ToList();

        // The statuses are the recording agencies' own picklist items, so their values and labels are theirs.
        var statusIds = latest.Select(e => e.StatusId).Distinct().ToList();
        var statuses = await db.PicklistItems.AsNoTracking()
            .Where(p => statusIds.Contains(p.Id) && agencies.Contains(p.AgencyId) && p.PicklistType == PicklistTypes.VehicleStatus)
            .Select(p => new { p.Id, p.AgencyId, p.Value, p.Label })
            .ToListAsync(cancellationToken);

        var shown = latest
            .Select(e => (Entry: e, Status: statuses.FirstOrDefault(s => s.Id == e.StatusId && s.AgencyId == e.AgencyId)))
            .Where(x => x.Status is not null && listed[x.Entry.AgencyId].Contains(x.Status.Value))
            .ToList();
        if (shown.Count == 0)
            return none;

        var names = new Dictionary<Guid, string>();
        foreach (var agencyId in shown.Select(x => x.Entry.AgencyId).Distinct())
            names[agencyId] = await directory.GetAgencyNameAsync(agencyId, cancellationToken) ?? "Another agency";

        return shown
            .GroupBy(x => x.Entry.VehicleId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<VehicleStatusNoticeDto>)g
                    .Select(x => new VehicleStatusNoticeDto(x.Status!.Value, x.Status.Label, names[x.Entry.AgencyId]))
                    .OrderBy(n => n.AgencyName, StringComparer.Ordinal)
                    .ThenBy(n => n.Status, StringComparer.Ordinal)
                    .ToList());
    }
}
