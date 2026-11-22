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
        CaseClock clock,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];

        var names = await users.GetDisplayNamesAsync(
            rows.Where(r => r.PrimaryInvestigatorUserId.HasValue).Select(r => r.PrimaryInvestigatorUserId!.Value),
            cancellationToken);
        var units = await UnitLabelsAsync(db, rows.Select(r => r.AssignedUnitId), cancellationToken);

        return rows.Select(r => Map(r, names, units, clock)).ToList();
    }

    public static CaseListItemDto Map(
        CaseReadModel r,
        IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, string> units,
        CaseClock clock)
    {
        var nowUtc = clock.NowUtc;
        // Age stops at closure: a case closed in a week is a week old forever.
        var ageEnd = r.ClosedAtUtc ?? nowUtc;
        var quietSince = QuietSince(r);
        int? daysSinceActivity = quietSince is { } since ? Math.Max(0, (int)(nowUtc - since).TotalDays) : null;
        var supplementDue = clock.SupplementDueOn(r);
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
            IsStalled: daysSinceActivity >= clock.StalledAfterDays,
            r.LastSupplementAtUtc,
            r.OpenTaskCount,
            r.NextTaskDueOn,
            HasOverdueTask: IsOpenStatus(r.Status) && r.NextTaskDueOn is { } due && due < clock.Today,
            supplementDue,
            IsSupplementOverdue: supplementDue is { } sd && sd < clock.Today);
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

    /// <summary>
    /// For the "Overdue" queue: the earliest date the case fell behind on, whether a task's due date
    /// or the progress supplement's. Null when nothing is overdue.
    /// </summary>
    public static DateOnly? OverdueSince(CaseReadModel r, CaseClock clock)
    {
        DateOnly? task = IsOpenStatus(r.Status) && r.NextTaskDueOn is { } due && due < clock.Today ? due : null;
        DateOnly? supplement = clock.SupplementDueOn(r) is { } sd && sd < clock.Today ? sd : null;
        return task is null ? supplement : supplement is null ? task : (task < supplement ? task : supplement);
    }

    private static bool IsOpenStatus(string status) =>
        status != nameof(CaseStatus.Suspended) && status != nameof(CaseStatus.Closed);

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
