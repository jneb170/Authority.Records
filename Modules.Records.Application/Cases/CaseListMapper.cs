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
        CaseScreeningSettings screening,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];

        var names = await users.GetDisplayNamesAsync(
            rows.SelectMany(r => new[] { r.PrimaryInvestigatorUserId, r.PendingRequestedByUserId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct(),
            cancellationToken);
        var units = await UnitLabelsAsync(db, rows.Select(r => r.AssignedUnitId), cancellationToken);
        var offenses = await TopOffensesAsync(db, rows.Select(r => r.IncidentId), cancellationToken);

        var access = db.Access;
        return rows
            .Select(r => ForReader(Map(r, names, units, clock, screening, offenses.GetValueOrDefault(r.IncidentId)), access))
            .ToList();
    }

    /// <summary>
    /// The rows as a screen shows them (roadmap 1.27): each incident summary with the details of a victim with a pseudonym
    /// on its incident replaced, unless the caller may see them (audited).
    /// </summary>
    public static async Task<IReadOnlyList<CaseListItemDto>> ScreenedAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<CaseListItemDto> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return rows;
        var screens = await Release.Pseudonyms.ScreenPseudonyms.LoadAsync(db, user, rows.Select(r => (Guid?)r.IncidentId), cancellationToken);
        if (screens.IsEmpty)
            return rows;
        var summary = await Release.Pseudonyms.ScreenPseudonyms.SummariesAsync(
            db, screens, rows.Select(r => (r.IncidentId, (string?)r.IncidentSummary)), CaseReadModel.MaxSummaryLength, cancellationToken);
        return rows.Select(r => r with { IncidentSummary = summary(r.IncidentId, r.IncidentSummary) ?? r.IncidentSummary }).ToList();
    }

    /// <summary>
    /// A case row as this reader may see it. A reader who cannot read arrests is not told an arrest is waiting to be
    /// filed, nor how long a defendant has been in custody since an arrest (roadmap 1.3), as the case's filing list
    /// does not tell them either.
    /// </summary>
    public static CaseListItemDto ForReader(CaseListItemDto dto, RecordAccess access) => access.CanReadArrests
        ? dto
        : dto with
        {
            UnfiledArrestAtUtc = null,
            FilingInCustodySinceUtc = null,
            DaysInCustodyUnfiled = null,
            IsInCustodyFilingOverdue = null,
        };

    public static CaseListItemDto Map(
        CaseReadModel r,
        IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, string> units,
        CaseClock clock,
        CaseScreeningSettings screening,
        IncidentOffense? offense)
    {
        var score = screening.Score(r.SolvabilityFactors);
        var nowUtc = clock.NowUtc;
        // Age stops at closure: a case closed in a week is a week old forever.
        var ageEnd = r.ClosedAtUtc ?? nowUtc;
        var quietSince = QuietSince(r);
        int? daysSinceActivity = quietSince is { } since ? Math.Max(0, (int)(nowUtc - since).TotalDays) : null;
        var supplementDue = clock.SupplementDueOn(r);
        int? inCustodyDays = IsOpenStatus(r.Status) && r.FilingInCustodySinceUtc is { } custody
            ? Math.Max(0, (int)(nowUtc - custody).TotalDays)
            : null;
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
            IsSupplementOverdue: supplementDue is { } sd && sd < clock.Today,
            r.AwaitingScreening,
            r.ScreeningDecision,
            r.SolvabilityFactors is null ? null : SolvabilityFactors.Split(r.SolvabilityFactors),
            score,
            screening.IsBelowThreshold(score),
            offense?.Name,
            offense?.LevelLabel,
            offense?.IsFelony ?? false,
            r.PendingRequestKind,
            r.PendingRequestDisposition,
            r.PendingRequestedAtUtc,
            r.PendingRequestedByUserId,
            r.PendingRequestedByUserId is { } requester ? names.GetValueOrDefault(requester) : null,
            r.RequestReturnedAtUtc,
            r.FilingDraftCount,
            r.FilingsAwaitingDecision,
            r.FilingNeedsRefiling,
            r.UnfiledArrestAtUtc,
            r.FilingInCustodySinceUtc,
            inCustodyDays,
            IsInCustodyFilingOverdue: inCustodyDays is { } d && clock.InCustodyFilingDays > 0 && d > clock.InCustodyFilingDays,
            r.LatestFilingStatus);
    }

    /// <summary>The most serious charge on an incident, for screening: seriousness decides as much as solvability.</summary>
    public sealed record IncidentOffense(string Name, string? LevelLabel, bool IsFelony);

    /// <summary>
    /// The most serious charge linked to each incident: the highest offense level, a felony
    /// recorded only as "Felony" next, then any other charge.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IncidentOffense>> TopOffensesAsync(
        IApplicationDbContext db, IEnumerable<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var ids = incidentIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, IncidentOffense>();

        var charges = await (
                from link in db.IncidentChargeLinks.AsNoTracking()
                where ids.Contains(link.IncidentId)
                join charge in db.Charges.AsNoTracking() on link.ChargeId equals charge.Id
                select new { link.IncidentId, charge.OffenseName, charge.OffenseLevel, charge.ChargeLevel, charge.StateClass })
            .ToListAsync(cancellationToken);

        return charges
            .Select(c => new
            {
                c.IncidentId,
                c.OffenseName,
                Level = c.OffenseLevel ?? OffenseLevels.FromLegacy(c.ChargeLevel, c.StateClass),
            })
            .GroupBy(c => c.IncidentId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var top = g.OrderBy(c => c.Level is { } l ? (int)l : int.MaxValue).ThenBy(c => c.OffenseName).First();
                    return new IncidentOffense(
                        top.OffenseName,
                        top.Level?.Label(),
                        g.Any(c => c.Level?.IsFelony() == true));
                });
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

        // Inactive units too: a case keeps the name of the unit it was routed to.
        return await db.OrgUnits.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
    }
}
