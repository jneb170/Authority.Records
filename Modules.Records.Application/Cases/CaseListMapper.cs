using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases;

/// <summary>Turns case read-model rows into queue rows, resolving investigator and unit names in bulk.</summary>
internal static class CaseListMapper
{
    public static async Task<IReadOnlyList<CaseListItemDto>> MapAsync(
        IApplicationDbContext db,
        IUserLookupService users,
        IReadOnlyCollection<CaseReadModel> rows,
        DateTime nowUtc,
        int stalledAfterDays,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];

        var names = await users.GetDisplayNamesAsync(
            rows.Where(r => r.PrimaryInvestigatorUserId.HasValue).Select(r => r.PrimaryInvestigatorUserId!.Value),
            cancellationToken);
        var units = await UnitLabelsAsync(db, rows.Select(r => r.AssignedUnitId), cancellationToken);

        return rows.Select(r => Map(r, names, units, nowUtc, stalledAfterDays)).ToList();
    }

    public static CaseListItemDto Map(
        CaseReadModel r,
        IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, string> units,
        DateTime nowUtc,
        int stalledAfterDays)
    {
        // Age stops at closure: a case closed in a week is a week old forever.
        var ageEnd = r.ClosedAtUtc ?? nowUtc;
        var quietSince = QuietSince(r);
        int? daysSinceActivity = quietSince is { } since ? Math.Max(0, (int)(nowUtc - since).TotalDays) : null;
        return new CaseListItemDto(
            r.Id,
            r.IncidentId,
            r.IncidentRecordNumber,
            r.IncidentNum,
            r.IncidentSummary,
            r.IncidentOccurredOn,
            r.Status,
            r.PrimaryInvestigatorUserId,
            r.PrimaryInvestigatorUserId is { } id ? names.GetValueOrDefault(id) : null,
            r.AssignedUnitId,
            r.AssignedUnitId is { } unit ? units.GetValueOrDefault(unit) : null,
            r.Disposition,
            r.OpenedAtUtc,
            r.AssignedAtUtc,
            r.StatusChangedAtUtc,
            r.ClosedAtUtc,
            AgeDays: Math.Max(0, (int)(ageEnd - r.OpenedAtUtc).TotalDays),
            DaysInStatus: Math.Max(0, (int)(nowUtc - r.StatusChangedAtUtc).TotalDays),
            r.LastActivityAtUtc,
            daysSinceActivity,
            IsStalled: daysSinceActivity >= stalledAfterDays);
    }

    /// <summary>
    /// For an assigned, open case: when the clock for "no recent activity" started, which is the
    /// later of the last activity and the assignment (a case handed over yesterday is not stalled
    /// because the previous investigator went quiet). Null for unassigned, suspended and closed cases.
    /// </summary>
    public static DateTime? QuietSince(CaseReadModel r)
    {
        if (!Enum.TryParse<CaseStatus>(r.Status, out var status) || !CaseStatuses.IsWorking(status))
            return null;

        var start = r.AssignedAtUtc ?? r.OpenedAtUtc;
        return r.LastActivityAtUtc is { } last && last > start ? last : start;
    }

    public static async Task<IReadOnlyDictionary<Guid, string>> UnitLabelsAsync(
        IApplicationDbContext db, IEnumerable<Guid?> unitIds, CancellationToken cancellationToken)
    {
        var ids = unitIds.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();

        return await db.PicklistItems.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.PicklistType == PicklistTypes.InvestigativeUnit)
            .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
    }
}
