using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.WorkNotices;

/// <summary>
/// Tells users what happened to their work (roadmap 4.4), from the events the records raise: a report that was returned or approved,
/// one they returned that is back, an answer to a request of theirs, a case or a task given to them, a task they gave that is done.
/// Nobody is told of what they did themselves.
/// <list type="bullet">
/// <item>It writes ids and codes only (<see cref="WorkNotice"/>). Whether the user may see the record is asked when they read the
/// notice, not here.</item>
/// <item>What comes next settles a notice: sending the report in again clears "returned" for everybody it told, a new investigator
/// clears the last one's, a task that is done or cancelled clears "you have a task".</item>
/// <item>An event can be delivered twice, or late. A notice is only ever replaced by a later event, so a second delivery changes
/// nothing and brings no cleared notice back; and one that asks for something is written only while the record still asks for it.</item>
/// </list>
/// Every read is past the agency filter and in system mode, so the work is the same in a user's save as in the outbox's delivery.
/// <para>
/// One notice is nobody's own work: a connection's automatic acceptance stopped itself (roadmap 1G.0 PR 23, A18), told to everyone who
/// may start it again (<see cref="PermissionHolders"/>). Without that service (a test that builds the handler by hand) it tells nobody.
/// </para>
/// </summary>
public sealed class WorkNoticeHandler(IApplicationDbContext db, PermissionHolders? holders = null) :
    INotificationHandler<IncidentReviewSubmittedDomainEvent>,
    INotificationHandler<IncidentReviewWithdrawnDomainEvent>,
    INotificationHandler<IncidentReviewReturnedDomainEvent>,
    INotificationHandler<IncidentReviewApprovedDomainEvent>,
    INotificationHandler<ArrestReviewSubmittedDomainEvent>,
    INotificationHandler<ArrestReviewWithdrawnDomainEvent>,
    INotificationHandler<ArrestReviewReturnedDomainEvent>,
    INotificationHandler<ArrestReviewApprovedDomainEvent>,
    INotificationHandler<SupplementReviewSubmittedDomainEvent>,
    INotificationHandler<SupplementReviewWithdrawnDomainEvent>,
    INotificationHandler<SupplementReviewReturnedDomainEvent>,
    INotificationHandler<SupplementReviewApprovedDomainEvent>,
    INotificationHandler<FieldContactSubmittedDomainEvent>,
    INotificationHandler<FieldContactReturnedDomainEvent>,
    INotificationHandler<IncidentReopenRequestedDomainEvent>,
    INotificationHandler<IncidentReopenRequestApprovedDomainEvent>,
    INotificationHandler<IncidentReopenRequestDeclinedDomainEvent>,
    INotificationHandler<CaseAssignedDomainEvent>,
    INotificationHandler<CaseUnassignedDomainEvent>,
    INotificationHandler<CaseClosureRequestedDomainEvent>,
    INotificationHandler<CaseClosureRequestDecidedDomainEvent>,
    INotificationHandler<CaseTaskAssignedDomainEvent>,
    INotificationHandler<CaseTaskChangedDomainEvent>,
    INotificationHandler<CaseTaskCompletedDomainEvent>,
    INotificationHandler<CaseTaskCancelledDomainEvent>,
    INotificationHandler<InterfaceConnectionChangedDomainEvent>
{
    // ---- Incident reports ----

    public async Task Handle(IncidentReviewSubmittedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.IncidentId, WorkNoticeTopics.Review, e.OccurredOnUtc, cancellationToken);
        if (await IncidentAsync(e.IncidentId, cancellationToken) is { } report && report.PendingReview?.Id == e.ReviewId
            && ReturnedBy(report.Reviews.Select(r => (r.Outcome, r.DecidedByUserId, r.DecidedAtUtc))) is { } reviewer)
            await TellAsync([reviewer], WorkNoticeKinds.BackForReview, Of(report), e.IncidentId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(IncidentReviewWithdrawnDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.IncidentId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);

    public async Task Handle(IncidentReviewReturnedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.IncidentId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await IncidentAsync(e.IncidentId, cancellationToken) is { ReviewStatus: ReviewStatuses.Returned } report)
            await TellAsync(await WritersAsync(report, e.SubmittedByUserId, cancellationToken),
                WorkNoticeKinds.Returned, Of(report), e.IncidentId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public async Task Handle(IncidentReviewApprovedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.IncidentId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await IncidentAsync(e.IncidentId, cancellationToken) is { } report)
            await TellAsync(await WritersAsync(report, e.SubmittedByUserId, cancellationToken),
                WorkNoticeKinds.Approved, Of(report), e.IncidentId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    // ---- Arrests ----

    public async Task Handle(ArrestReviewSubmittedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.ArrestId, WorkNoticeTopics.Review, e.OccurredOnUtc, cancellationToken);
        if (await ArrestAsync(e.ArrestId, cancellationToken) is { } arrest && arrest.PendingReview?.Id == e.ReviewId
            && ReturnedBy(arrest.Reviews.Select(r => (r.Outcome, r.DecidedByUserId, r.DecidedAtUtc))) is { } reviewer)
            await TellAsync([reviewer], WorkNoticeKinds.BackForReview, Of(arrest), e.ArrestId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(ArrestReviewWithdrawnDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.ArrestId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);

    public async Task Handle(ArrestReviewReturnedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.ArrestId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await ArrestAsync(e.ArrestId, cancellationToken) is { ReviewStatus: ReviewStatuses.Returned } arrest)
            await TellAsync(await WritersAsync(arrest, e.SubmittedByUserId, cancellationToken),
                WorkNoticeKinds.Returned, Of(arrest), e.ArrestId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public async Task Handle(ArrestReviewApprovedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.ArrestId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await ArrestAsync(e.ArrestId, cancellationToken) is { } arrest)
            await TellAsync(await WritersAsync(arrest, e.SubmittedByUserId, cancellationToken),
                WorkNoticeKinds.Approved, Of(arrest), e.ArrestId, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    // ---- Supplements: told on their incident, one notice for each supplement ----

    public async Task Handle(SupplementReviewSubmittedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.NarrativeLinkId, WorkNoticeTopics.Review, e.OccurredOnUtc, cancellationToken);
        if (await SupplementAsync(e.NarrativeLinkId, cancellationToken) is { } supplement && supplement.PendingSupplementReview?.Id == e.ReviewId
            && ReturnedBy(supplement.SupplementReviews.Select(r => (r.Outcome, r.DecidedByUserId, r.DecidedAtUtc))) is { } reviewer
            && await IncidentAsync(e.IncidentId, cancellationToken) is { } report)
            await TellAsync([reviewer], WorkNoticeKinds.SupplementBackForReview, Of(report), supplement.Id, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(SupplementReviewWithdrawnDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.NarrativeLinkId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);

    public async Task Handle(SupplementReviewReturnedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.NarrativeLinkId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await SupplementAsync(e.NarrativeLinkId, cancellationToken) is { ReviewStatus: ReviewStatuses.Returned } supplement
            && await IncidentAsync(e.IncidentId, cancellationToken) is { } report)
            await TellAsync([.. supplement.SupplementWritersOf(), e.SubmittedByUserId],
                WorkNoticeKinds.SupplementReturned, Of(report), supplement.Id, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    public async Task Handle(SupplementReviewApprovedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.NarrativeLinkId, WorkNoticeTopics.BackForReview, e.OccurredOnUtc, cancellationToken);
        if (await SupplementAsync(e.NarrativeLinkId, cancellationToken) is { } supplement
            && await IncidentAsync(e.IncidentId, cancellationToken) is { } report)
            await TellAsync([.. supplement.SupplementWritersOf(), e.SubmittedByUserId],
                WorkNoticeKinds.SupplementApproved, Of(report), supplement.Id, e.UserId, e.OccurredOnUtc, cancellationToken);
    }

    // ---- Field contacts ----

    public Task Handle(FieldContactSubmittedDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.FieldContactId, WorkNoticeTopics.Review, e.OccurredOnUtc, cancellationToken);

    public async Task Handle(FieldContactReturnedDomainEvent e, CancellationToken cancellationToken)
    {
        var contact = await db.FieldContacts.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(c => c.Id == e.FieldContactId && c.ContactStatus == FieldContactStatus.Draft)
            .Select(c => new { c.Id, c.JurisdictionId, c.AgencyId, c.CreatedBy })
            .FirstOrDefaultAsync(cancellationToken);
        if (contact is not null)
            await TellAsync([contact.CreatedBy, e.SubmittedByUserId ?? Guid.Empty, .. await OfficersAsync(RestrictableRecordTypes.FieldContact, contact.Id, OfficerOfRecordRoles.Reporting, cancellationToken)],
                WorkNoticeKinds.Returned, new Record(RestrictableRecordTypes.FieldContact, contact.Id, contact.JurisdictionId, contact.AgencyId),
                contact.Id, e.ReturnedByUserId, e.OccurredOnUtc, cancellationToken);
    }

    // ---- Requests to reopen a closed report ----

    // Asking again settles the asker's own answer, not a colleague's, who may not have read theirs; so it is with a case's request.
    public Task Handle(IncidentReopenRequestedDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.IncidentId, WorkNoticeTopics.Reopen, e.OccurredOnUtc, cancellationToken, only: e.UserId);

    public Task Handle(IncidentReopenRequestApprovedDomainEvent e, CancellationToken cancellationToken) =>
        AnswerAsync(WorkNoticeKinds.ReopenApproved, e.IncidentId, e.RequestedByUserId, e.UserId, e.OccurredOnUtc, cancellationToken);

    public Task Handle(IncidentReopenRequestDeclinedDomainEvent e, CancellationToken cancellationToken) =>
        AnswerAsync(WorkNoticeKinds.ReopenDeclined, e.IncidentId, e.RequestedByUserId, e.UserId, e.OccurredOnUtc, cancellationToken);

    private async Task AnswerAsync(string kind, Guid incidentId, Guid askedBy, Guid by, DateTime atUtc, CancellationToken cancellationToken)
    {
        if (await IncidentAsync(incidentId, cancellationToken) is { } report)
            await TellAsync([askedBy], kind, Of(report), incidentId, by, atUtc, cancellationToken);
    }

    // ---- Cases ----

    public async Task Handle(CaseAssignedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.CaseId, WorkNoticeTopics.Assignment, e.OccurredOnUtc, cancellationToken, but: e.InvestigatorUserId);
        if (await CaseAsync(e.CaseId, cancellationToken) is { } @case && @case.PrimaryInvestigatorUserId == e.InvestigatorUserId
            // The case may only have moved to another unit: its investigator knows it already.
            && e.PreviousInvestigatorUserId != e.InvestigatorUserId)
            await TellAsync([e.InvestigatorUserId], WorkNoticeKinds.CaseAssigned, Of(@case), e.CaseId, e.ChangedByUserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(CaseUnassignedDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.CaseId, WorkNoticeTopics.Assignment, e.OccurredOnUtc, cancellationToken);

    public Task Handle(CaseClosureRequestedDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.CaseId, WorkNoticeTopics.CaseRequest, e.OccurredOnUtc, cancellationToken, only: e.ChangedByUserId);

    public async Task Handle(CaseClosureRequestDecidedDomainEvent e, CancellationToken cancellationToken)
    {
        var kind = e.Outcome switch
        {
            CaseClosureRequests.Approved => WorkNoticeKinds.CaseRequestApproved,
            CaseClosureRequests.Returned => WorkNoticeKinds.CaseRequestReturned,
            _ => null, // withdrawn
        };
        if (kind is not null && await CaseAsync(e.CaseId, cancellationToken) is { } @case
            && @case.ClosureRequests.FirstOrDefault(r => r.Id == e.RequestId) is { } request)
            await TellAsync([request.RequestedByUserId], kind, Of(@case), e.CaseId, e.ChangedByUserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(CaseTaskAssignedDomainEvent e, CancellationToken cancellationToken) =>
        GiveTaskAsync(e.CaseId, e.TaskId, e.AssigneeUserId, e.ChangedByUserId, e.OccurredOnUtc, cancellationToken);

    public async Task Handle(CaseTaskChangedDomainEvent e, CancellationToken cancellationToken)
    {
        // A new date alone is no news of its own: the notice reads the date from the task.
        if (e.PreviousAssigneeUserId == e.AssigneeUserId)
            return;
        await SettleAsync(e.TaskId, WorkNoticeTopics.Task, e.OccurredOnUtc, cancellationToken, but: e.AssigneeUserId);
        await GiveTaskAsync(e.CaseId, e.TaskId, e.AssigneeUserId, e.ChangedByUserId, e.OccurredOnUtc, cancellationToken);
    }

    private async Task GiveTaskAsync(Guid caseId, Guid taskId, Guid assignee, Guid by, DateTime atUtc, CancellationToken cancellationToken)
    {
        if (await TaskAsync(taskId, cancellationToken) is { Status: CaseTaskStatus.Open } task && task.AssigneeUserId == assignee)
            await TellAsync([assignee], WorkNoticeKinds.TaskAssigned, Of(task, caseId), taskId, by, atUtc, cancellationToken);
    }

    public async Task Handle(CaseTaskCompletedDomainEvent e, CancellationToken cancellationToken)
    {
        await SettleAsync(e.TaskId, WorkNoticeTopics.Task, e.OccurredOnUtc, cancellationToken);
        if (await TaskAsync(e.TaskId, cancellationToken) is { } task)
            await TellAsync([task.AssignedByUserId], WorkNoticeKinds.TaskDone, Of(task, e.CaseId), e.TaskId, e.ChangedByUserId, e.OccurredOnUtc, cancellationToken);
    }

    public Task Handle(CaseTaskCancelledDomainEvent e, CancellationToken cancellationToken) =>
        SettleAsync(e.TaskId, WorkNoticeTopics.Task, e.OccurredOnUtc, cancellationToken);

    // ---- Interface connections: automatic acceptance stopped itself (roadmap 1G.0 PR 23, A18) ----

    public async Task Handle(InterfaceConnectionChangedDomainEvent e, CancellationToken cancellationToken)
    {
        switch (e.Acceptance)
        {
            case InterfaceAcceptanceTurn.StartedAgain:
                // Somebody answered it: nobody else has to.
                await SettleAsync(e.ConnectionId, WorkNoticeTopics.AcceptanceStop, e.OccurredOnUtc, cancellationToken);
                return;
            case InterfaceAcceptanceTurn.Stopped when holders is not null:
                var connection = await db.InterfaceConnections.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                    .Where(c => c.Id == e.ConnectionId && c.AgencyId == e.AgencyId)
                    .Select(c => new { c.Id, c.JurisdictionId, c.AgencyId, c.Status, c.AcceptanceStoppedUtc, c.AcceptanceStopReason })
                    .FirstOrDefaultAsync(cancellationToken);
                // Only while the stop stands: an event delivered late tells nobody of one that was answered since.
                if (connection is null || connection.Status == InterfaceConnectionStatus.Retired
                    || (connection.AcceptanceStoppedUtc is null && connection.AcceptanceStopReason is null))
                    return;
                await TellAsync(
                    await holders.InAgencyAsync(connection.AgencyId, Permissions.InterfaceActivate, cancellationToken),
                    WorkNoticeKinds.AcceptanceStopped,
                    new Record(WorkNoticeRecordTypes.InterfaceConnection, connection.Id, connection.JurisdictionId, connection.AgencyId),
                    connection.Id,
                    // Whoever put the new matching live that stopped it was told so then; the engine's stop is nobody's.
                    e.AcceptanceStoppedFor ?? Guid.Empty, e.OccurredOnUtc, cancellationToken);
                return;
        }
    }

    // ---- What the events are about, past the agency filter ----

    private sealed record Record(string Type, Guid Id, Guid JurisdictionId, Guid AgencyId);

    private static Record Of(Incident i) => new(PinnedRecordTypes.Incident, i.Id, i.JurisdictionId, i.AgencyId);
    private static Record Of(Arrest a) => new(PinnedRecordTypes.Arrest, a.Id, a.JurisdictionId, a.AgencyId);
    private static Record Of(Case c) => new(PinnedRecordTypes.Case, c.Id, c.JurisdictionId, c.AgencyId);
    private static Record Of(CaseTask t, Guid caseId) => new(PinnedRecordTypes.Case, caseId, t.JurisdictionId, t.AgencyId);

    private Task<Incident?> IncidentAsync(Guid id, CancellationToken cancellationToken) =>
        db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, cancellationToken);

    private Task<Arrest?> ArrestAsync(Guid id, CancellationToken cancellationToken) =>
        db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

    private Task<NarrativeLink?> SupplementAsync(Guid linkId, CancellationToken cancellationToken) =>
        db.NarrativeLinks.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstOrDefaultAsync(l => l.Id == linkId, cancellationToken);

    private Task<Case?> CaseAsync(Guid id, CancellationToken cancellationToken) =>
        db.Cases.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    private Task<CaseTask?> TaskAsync(Guid id, CancellationToken cancellationToken) =>
        db.CaseTasks.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    /// <summary>Those the "returned to me" queue lists a report for: who wrote it, who sent it in, and the officer who answers for it.</summary>
    private async Task<IReadOnlyList<Guid>> WritersAsync(Incident report, Guid submittedBy, CancellationToken cancellationToken) =>
        [report.CreatedBy, submittedBy, .. await OfficersAsync(RestrictableRecordTypes.Incident, report.Id, OfficerOfRecordRoles.Reporting, cancellationToken)];

    private async Task<IReadOnlyList<Guid>> WritersAsync(Arrest arrest, Guid submittedBy, CancellationToken cancellationToken) =>
        [arrest.CreatedBy, submittedBy, .. await OfficersAsync(RestrictableRecordTypes.Arrest, arrest.Id, OfficerOfRecordRoles.Arresting, cancellationToken)];

    private Task<List<Guid>> OfficersAsync(string recordType, Guid recordId, string role, CancellationToken cancellationToken) =>
        db.OfficersOfRecord.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(o => o.OwnerType == recordType && o.OwnerId == recordId && o.Role == role && o.UserId != null)
            .Select(o => o.UserId!.Value)
            .ToListAsync(cancellationToken);

    /// <summary>Who returned the report, when a return is the last decision made on it.</summary>
    private static Guid? ReturnedBy(IEnumerable<(string Outcome, Guid? By, DateTime? At)> reviews) =>
        reviews.Where(r => r.Outcome is ReviewOutcomes.Returned or ReviewOutcomes.Approved).OrderByDescending(r => r.At)
            .Select(r => r.Outcome == ReviewOutcomes.Returned ? r.By : null).FirstOrDefault();

    // ---- The notices ----

    private IQueryable<WorkNotice> Notices => db.WorkNotices.IgnoreQueryFilters([QueryFilterNames.Agency]);

    /// <summary>Tells each of <paramref name="users"/> but the one who did it, in place of what they were told of the same topic before.</summary>
    private async Task TellAsync(
        IEnumerable<Guid> users, string kind, Record record, Guid aboutId, Guid by, DateTime atUtc, CancellationToken cancellationToken)
    {
        var topic = WorkNoticeKinds.TopicOf(kind);
        foreach (var user in users.Distinct().Where(u => u != Guid.Empty && u != by))
        {
            if (await ReplaceAsync(user))
                continue;
            var notice = new WorkNotice(record.JurisdictionId, record.AgencyId, user, kind, record.Type, record.Id, aboutId, by, atUtc);
            db.WorkNotices.Add(notice);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another event about the same thing was told at the same moment: the row is there now. Anything else is a failure.
                db.WorkNotices.Remove(notice);
                if (!await ReplaceAsync(user))
                    throw;
                continue;
            }
            await Notices.Where(n => n.UserId == user && n.AgencyId == record.AgencyId)
                .OrderByDescending(n => n.HappenedAtUtc).ThenBy(n => n.Id)
                .Skip(WorkNotice.MaxPerUser)
                .ExecuteDeleteAsync(cancellationToken);
        }

        // True when the user has a row for it, which says the later of the two from now on.
        async Task<bool> ReplaceAsync(Guid user)
        {
            var row = Notices.Where(n => n.AboutId == aboutId && n.Topic == topic && n.UserId == user && n.AgencyId == record.AgencyId);
            return await row.Where(n => n.HappenedAtUtc < atUtc).ExecuteUpdateAsync(s => s
                       .SetProperty(n => n.Kind, kind)
                       .SetProperty(n => n.ByUserId, by)
                       .SetProperty(n => n.HappenedAtUtc, atUtc)
                       .SetProperty(n => n.ClearedAtUtc, (DateTime?)null), cancellationToken) > 0
                   || await row.AnyAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Clears what users were told of a topic before now, because of what happened since: everybody's, everybody's <paramref name="but"/>
    /// one user's, or <paramref name="only"/> one user's.
    /// </summary>
    private Task SettleAsync(
        Guid aboutId, string topic, DateTime atUtc, CancellationToken cancellationToken, Guid? but = null, Guid? only = null) =>
        Notices.Where(n => n.AboutId == aboutId && n.Topic == topic && n.ClearedAtUtc == null && n.HappenedAtUtc <= atUtc
                           && n.UserId != (but ?? Guid.Empty) && (only == null || n.UserId == only))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ClearedAtUtc, atUtc), cancellationToken);
}
