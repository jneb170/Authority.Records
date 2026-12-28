using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.PropertyItems;

/// <summary>
/// D10: the agencies that tell their neighbours they reported an item stolen. Another agency in the
/// jurisdiction whose <see cref="ConfigurationKeys.PropertyStolenNotice"/> is
/// <see cref="PropertyStolenNoticeModes.AgencyName"/> is named while it holds a current Stolen
/// involvement on the item that no recovery of its own has answered. With no recovery, every theft
/// counts, dated or not. With recoveries, a theft counts only when it has a date after the date of
/// every one of them: a recovery answers a theft entered before it or after it and an undated one,
/// and a later theft of the same item shows again. Involvements on a voided or deleted report do not count. Only the agency's name
/// is given: never the report, its number, date, owner, value or remarks. The viewer's own agency is
/// never named (its reports are its own to read), and an agency with the setting off never is.
/// </summary>
internal static class PropertyStolenNotices
{
    /// <summary>The candidates with <c>ReportedStolenBy</c> filled in for the viewer's agency.</summary>
    public static async Task<List<PropertyMatchCandidateDto>> WithNoticesAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IEnumerable<PropertyMatchCandidateDto> candidates,
        Guid viewerAgencyId,
        CancellationToken cancellationToken)
    {
        var list = candidates.ToList();
        var notices = await ForItemsAsync(db, directory, list.Select(c => c.PropertyItemId).Distinct().ToList(), viewerAgencyId, cancellationToken);
        return list.Select(c => c with { ReportedStolenBy = notices.GetValueOrDefault(c.PropertyItemId) ?? [] }).ToList();
    }

    /// <summary>The agency names to show on each item, for the viewer's agency; items with none are left out.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ForItemsAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IReadOnlyCollection<Guid> itemIds,
        Guid viewerAgencyId,
        CancellationToken cancellationToken)
    {
        var none = new Dictionary<Guid, IReadOnlyList<string>>();
        if (itemIds.Count == 0)
            return none;

        // Agencies that switched the notice on. Settings are per agency but readable in the jurisdiction, and only there
        // (its filter stays on, as it does on the queries below): a choice stored in another one never speaks here.
        var settings = await AgencySettings.ReadEveryAgencyAsync(db, [ConfigurationKeys.PropertyStolenNotice], anyJurisdiction: false, cancellationToken);
        var agencies = settings.AgencyIds
            .Where(a => a != viewerAgencyId
                        && settings.For(a).Effective(ConfigurationKeys.PropertyStolenNotice) == PropertyStolenNoticeModes.AgencyName)
            .ToHashSet();
        if (agencies.Count == 0)
            return none;

        var roles = await db.PicklistItems.AsNoTracking()
            .Where(p => agencies.Contains(p.AgencyId) && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                        && (p.Value == NibrsCodes.LossStolen || p.Value == NibrsCodes.LossRecovered))
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        if (roles.Count == 0)
            return none;
        var roleIds = roles.Select(r => r.Id).ToList();
        var stolenRoleIds = roles.Where(r => r.Value == NibrsCodes.LossStolen).Select(r => r.Id).ToHashSet();

        // Their current Stolen and Recovered involvements on these items. The agency filter is
        // lifted for this yes-or-no only: nothing but the agency id leaves this method.
        var involvements = await db.PropertyInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(x => itemIds.Contains(x.PropertyItemId) && agencies.Contains(x.AgencyId) && roleIds.Contains(x.RoleId))
            .Select(x => new { x.PropertyItemId, x.AgencyId, x.RoleId, x.InvolvedOn, x.OwnerType, x.OwnerId })
            .ToListAsync(cancellationToken);
        if (involvements.Count == 0)
            return none;

        var live = await LiveOwnersAsync(db, involvements.Select(x => (x.OwnerType, x.OwnerId)).Distinct().ToList(), cancellationToken);
        var reporting = involvements
            .Where(x => live.Contains((x.OwnerType, x.OwnerId)))
            .GroupBy(x => (x.PropertyItemId, x.AgencyId))
            .Where(g =>
            {
                var recoveries = g.Where(x => !stolenRoleIds.Contains(x.RoleId)).Select(x => x.InvolvedOn?.Date).ToList();
                return g.Where(x => stolenRoleIds.Contains(x.RoleId))
                    .Any(theft => recoveries.Count == 0
                                  || (theft.InvolvedOn is { } stolenOn && recoveries.All(r => r is { } recoveredOn && stolenOn.Date > recoveredOn)));
            })
            .Select(g => g.Key)
            .ToList();
        if (reporting.Count == 0)
            return none;

        var names = new Dictionary<Guid, string>();
        foreach (var agencyId in reporting.Select(r => r.AgencyId).Distinct())
            names[agencyId] = await directory.GetAgencyNameAsync(agencyId, cancellationToken) ?? "Another agency";

        return reporting
            .GroupBy(r => r.PropertyItemId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(r => names[r.AgencyId]).Order(StringComparer.Ordinal).ToList());
    }

    private static readonly string[] OtherAgenciesReports = [QueryFilterNames.Agency, QueryFilterNames.Visibility];

    /// <summary>The reports that still stand: not deleted, not sealed by a court, and for an incident not voided.</summary>
    private static async Task<HashSet<(string, Guid)>> LiveOwnersAsync(
        IApplicationDbContext db, IReadOnlyList<(string OwnerType, Guid OwnerId)> owners, CancellationToken cancellationToken)
    {
        var live = new HashSet<(string, Guid)>();
        var incidentIds = owners.Where(o => o.OwnerType == InvolvementOwnerTypes.Incident).Select(o => o.OwnerId).ToList();
        var arrestIds = owners.Where(o => o.OwnerType == InvolvementOwnerTypes.Arrest).Select(o => o.OwnerId).ToList();
        var citationIds = owners.Where(o => o.OwnerType == InvolvementOwnerTypes.Citation).Select(o => o.OwnerId).ToList();

        // Agency filter lifted (the reports are other agencies'), and Visibility with it: the caller is in another
        // agency and is told only that agency's name, and a protective notice must not go quiet because the report
        // became restricted (D36). Soft delete stays on. A report a court sealed is the exception (roadmap 1.20 PR 7b-1b; 3.3 D25):
        // the notice would tell another agency that the sealed report is there, so it is left out, for everybody. Its custodian is
        // shown the items before the seal is carried out (GetCourtOrderClosesWithQuery).
        var sealedRecords = SealedRecords.Ids(db);
        if (incidentIds.Count > 0)
            foreach (var id in await db.Incidents.AsNoTracking().IgnoreQueryFilters(OtherAgenciesReports)
                         .Where(i => incidentIds.Contains(i.Id) && i.Status != RecordStatus.Voided && !sealedRecords.Contains(i.Id))
                         .Select(i => i.Id).ToListAsync(cancellationToken))
                live.Add((InvolvementOwnerTypes.Incident, id));
        if (arrestIds.Count > 0)
            foreach (var id in await db.Arrests.AsNoTracking().IgnoreQueryFilters(OtherAgenciesReports)
                         .Where(a => arrestIds.Contains(a.Id) && !sealedRecords.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken))
                live.Add((InvolvementOwnerTypes.Arrest, id));
        if (citationIds.Count > 0)
            foreach (var id in await db.Citations.AsNoTracking().IgnoreQueryFilters(OtherAgenciesReports)
                         .Where(c => citationIds.Contains(c.Id) && !sealedRecords.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken))
                live.Add((InvolvementOwnerTypes.Citation, id));
        return live;
    }
}
