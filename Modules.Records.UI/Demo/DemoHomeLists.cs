using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The notifications and to-dos a new demo visitor finds on Home (roadmap 4.4), so both boxes show what they are for: two or three of
/// each, for the role they chose. They are the visitor's own rows, as the records' events and the visitor's own typing make them. The
/// notifications lead to seeded reports and cases that stand as they are told, by whoever did it there, and are read under the
/// visitor's own permissions like any other.
/// </summary>
public sealed class DemoHomeLists(IApplicationDbContextFactory contexts, TimeProvider timeProvider, ILogger<DemoHomeLists> logger)
{
    /// <summary>What each role is told, the latest first, with the report's number.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Kind, string IncidentNum)>> Notices =
        new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.Ordinal)
        {
            [DemoVisitorRoles.Supervisor.Key] = [(WorkNoticeKinds.BackForReview, "26-004593"), (WorkNoticeKinds.TaskDone, "26-004588")],
            [DemoVisitorRoles.Patrol.Key] = [(WorkNoticeKinds.Approved, "26-004588"), (WorkNoticeKinds.Approved, DemoRecentRecords.Burglary)],
            [DemoVisitorRoles.Records.Key] = [(WorkNoticeKinds.TaskDone, "26-004588"), (WorkNoticeKinds.Approved, "26-004466")],
        };

    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ToDos =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [DemoVisitorRoles.Supervisor.Key] = ["Look over the reports waiting for review before shift change", "Set next week's ride-along"],
            [DemoVisitorRoles.Patrol.Key] = ["Drop the store video off at the evidence window", "Return the loaner radio"],
            [DemoVisitorRoles.Records.Key] = ["Check the crime report errors before the monthly submission", "Order more citation paper"],
        };

    private static readonly TimeSpan[] Ago = [TimeSpan.FromMinutes(25), TimeSpan.FromHours(4), TimeSpan.FromHours(22)];

    /// <summary>Adds them. A demo without the seeded records, or a failure, leaves the visitor empty boxes.</summary>
    public async Task AddAsync(ApplicationUser visitor, DemoVisitorRole role, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var lease = contexts.Create();
            var db = lease.Context;
            var userId = Guid.Parse(visitor.Id);
            var now = timeProvider.GetUtcNow().UtcDateTime;

            foreach (var ((kind, number), ago) in Notices.GetValueOrDefault(role.Key, []).Zip(Ago))
                if (await FindAsync(db, visitor.AgencyId, kind, number, cancellationToken) is { } found)
                    db.WorkNotices.Add(new WorkNotice(
                        visitor.JurisdictionId, visitor.AgencyId, userId, kind, found.RecordType, found.RecordId, found.AboutId, found.By, now - ago));
            foreach (var (text, ago) in ToDos.GetValueOrDefault(role.Key, []).Zip(Ago.Reverse()))
                db.OwnToDos.Add(new OwnToDo(visitor.JurisdictionId, visitor.AgencyId, userId, text, now - ago));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never in the way of the account.
            logger.LogWarning(ex, "Could not give a new demo visitor their first notifications and to-dos.");
        }
    }

    /// <summary>
    /// Puts what a seeded case's investigator was told of it at the time the case says it happened, so an officer's Home is not full of
    /// news from months ago. The tasks keep theirs.
    /// </summary>
    internal static Task BackdateCaseAsync(IApplicationDbContext db, Guid caseId, DateTime assignedAt, DateTime statusAt) =>
        db.WorkNotices.IgnoreQueryFilters().Where(n => n.RecordId == caseId && n.Topic != WorkNoticeTopics.Task)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.HappenedAtUtc, n => n.Topic == WorkNoticeTopics.Assignment ? assignedAt : statusAt));

    /// <summary>The record the notice leads to and who did it there; null when the demo's records do not stand so.</summary>
    /// <remarks>The visitor is not signed in yet: there is no session to take the agency from, so the filters are left out and it is named here.</remarks>
    private static async Task<(string RecordType, Guid RecordId, Guid AboutId, Guid By)?> FindAsync(
        IApplicationDbContext db, Guid agencyId, string kind, string incidentNum, CancellationToken cancellationToken)
    {
        var report = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(i => i.AgencyId == agencyId && i.IncidentNum == incidentNum && !i.IsDeleted, cancellationToken);
        if (report is null)
            return null;
        if (kind == WorkNoticeKinds.TaskDone)
        {
            var task = await db.CaseTasks.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.IncidentId == report.Id && t.Status == CaseTaskStatus.Done).OrderByDescending(t => t.CompletedOnUtc)
                .Select(t => new { t.Id, t.CaseId, t.CompletedByUserId }).FirstOrDefaultAsync(cancellationToken);
            return task?.CompletedByUserId is { } doneBy ? (PinnedRecordTypes.Case, task.CaseId, task.Id, doneBy) : null;
        }
        var by = kind == WorkNoticeKinds.BackForReview
            ? report.PendingReview?.SubmittedByUserId
            : report.Reviews.Where(r => r.Outcome == ReviewOutcomes.Approved).MaxBy(r => r.DecidedAtUtc)?.DecidedByUserId;
        return by is { } user ? (PinnedRecordTypes.Incident, report.Id, report.Id, user) : null;
    }
}
