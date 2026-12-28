using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases;

internal static class CaseTaskQueries
{
    /// <summary>
    /// Open tasks assigned to <paramref name="userId"/>, on cases whose incident has not been deleted
    /// or voided and that the user can see (<see cref="RecordAccess"/>, roadmap 1.3), in the user's agency.
    /// </summary>
    public static IQueryable<CaseTask> OpenTasksFor(IApplicationDbContext db, Guid userId)
    {
        var visibleCases = db.CaseReadModels.WhereVisibleTo(db.Access);
        return db.CaseTasks.AsNoTracking()
            .Where(t => t.AssigneeUserId == userId && t.Status == CaseTaskStatus.Open)
            .Where(t => visibleCases.Any(c => c.Id == t.CaseId && !c.IncidentRemoved));
    }

    /// <summary>Maps tasks to DTOs, resolving type labels and user names in bulk.</summary>
    public static async Task<IReadOnlyList<CaseTaskDto>> ToDtosAsync(
        IApplicationDbContext db,
        IUserLookupService users,
        IReadOnlyCollection<CaseTask> tasks,
        Guid agencyId,
        CaseClock clock,
        CancellationToken cancellationToken)
    {
        if (tasks.Count == 0)
            return [];

        var labels = await TypeLabelsAsync(db, agencyId, tasks.Select(t => t.TypeCode), cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            tasks.SelectMany(t => new[] { (Guid?)t.AssigneeUserId, t.AssignedByUserId, t.CompletedByUserId, t.CancelledByUserId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value),
            cancellationToken);

        var closedMoments = await CaseFilingSeals.MomentsOfClosedAsync(db, tasks.Select(t => t.CaseId).Distinct().ToList(), cancellationToken);
        return tasks.Select(t => ToDto(t, labels, names, clock, closedMoments)).ToList();
    }

    /// <param name="closedMoments">
    /// From <see cref="CaseFilingSeals.MomentsOfClosedAsync"/>. The task that a prosecutor's return of a filing gave quotes the filing and the prosecutor:
    /// where the filing is closed to the reader with its sealed arrest (3.3 B15 g), the task asks for what its type says and no more.
    /// </param>
    public static CaseTaskDto ToDto(
        CaseTask t,
        IReadOnlyDictionary<string, string> labels,
        IReadOnlyDictionary<Guid, string> names,
        CaseClock clock,
        IReadOnlySet<(Guid CaseId, DateTime OnUtc)> closedMoments)
    {
        var overdue = t.IsOverdueOn(clock.Today);
        var typeLabel = labels.GetValueOrDefault(t.TypeCode) ?? t.TypeCode;
        string? Name(Guid? id) => id is { } v ? names.GetValueOrDefault(v) ?? "Unknown user" : null;
        return new CaseTaskDto(
            t.Id,
            t.CaseId,
            t.TypeCode,
            typeLabel,
            closedMoments.Contains((t.CaseId, t.AssignedOnUtc)) ? typeLabel : t.Instructions,
            t.AssigneeUserId,
            Name(t.AssigneeUserId),
            t.DueOn,
            t.Status.ToString(),
            overdue,
            overdue ? clock.Today.DayNumber - t.DueOn.DayNumber : 0,
            t.AssignedOnUtc,
            t.AssignedByUserId,
            Name(t.AssignedByUserId),
            t.CompletedOnUtc,
            Name(t.CompletedByUserId),
            t.CompletedActivityId,
            t.CancelledOnUtc,
            Name(t.CancelledByUserId),
            t.CancelReason);
    }

    public static async Task<IReadOnlyDictionary<string, string>> TypeLabelsAsync(
        IApplicationDbContext db, Guid agencyId, IEnumerable<string> typeCodes, CancellationToken cancellationToken)
    {
        var codes = typeCodes.Distinct().ToList();
        if (codes.Count == 0)
            return new Dictionary<string, string>();

        return await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId &&
                        p.PicklistType == PicklistTypes.CaseActivityType &&
                        codes.Contains(p.Value))
            .ToDictionaryAsync(p => p.Value, p => p.Label, cancellationToken);
    }
}
