using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Incidents.Review.Queries;

/// <summary>
/// An incident report's review (roadmap 1.1): where it stands, its history, and what the current user may do
/// with it. Pages and the API show the buttons these flags allow, never role names; the commands enforce the
/// same rules. Return comments and approval notes are given only to the report's authors and to holders of
/// <c>incident.approve</c>; other readers see that a decision happened, by whom and when.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentReviewQuery(Guid IncidentId) : IRequest<IncidentReviewDto>;

public sealed record IncidentReviewDto(
    Guid IncidentId,
    string ReviewStatus,
    string ReviewStatusLabel,
    bool ApprovalRequired,
    string ApprovalMode,
    DateTime? ApprovedAtUtc,
    Guid? ApprovedByUserId,
    string? ApprovedByName,
    bool ApprovalWasSelf,
    Guid? PendingReviewId,
    IReadOnlyList<IncidentReviewEntryDto> History,
    IncidentReviewActionsDto Actions,
    /// <summary>What a change to an approved report needs: one of <c>ReportAmendmentModes</c> (only Audited acts until PR 3c).</summary>
    string AmendmentMode,
    /// <summary>A change was saved in an amendment since the last approval: "changed after approval".</summary>
    bool ChangedAfterApproval,
    /// <summary>Every amendment of the approved report, newest first.</summary>
    IReadOnlyList<IncidentAmendmentDto> Amendments,
    /// <summary>The request to reopen the closed report waiting for a decision (1.1 PR 8), if any.</summary>
    Guid? PendingReopenRequestId,
    /// <summary>Every request to reopen the report, newest first.</summary>
    IReadOnlyList<IncidentReopenRequestDto> ReopenRequests);

/// <summary>
/// A request to reopen the closed report (1.1 PR 8): who asked, when and why, and how it ended. The reason is shown to
/// every reader of the report, as the reopen reason it becomes is; a decline's reason only to the requester and to holders
/// of <c>incident.reopen</c>.
/// </summary>
public sealed record IncidentReopenRequestDto(
    Guid RequestId,
    Guid RequestedByUserId,
    string? RequestedByName,
    DateTime RequestedAtUtc,
    string Reason,
    string Outcome,
    string OutcomeLabel,
    Guid? DecidedByUserId,
    string? DecidedByName,
    DateTime? DecidedAtUtc,
    /// <summary>Null when the viewer may not read it, or there is none.</summary>
    string? DeclineReason,
    bool DeclineReasonHidden);

/// <summary>An approved report taken for editing (PR 3): who, when and why, and whether anything was changed in it.</summary>
public sealed record IncidentAmendmentDto(
    Guid AmendmentId,
    Guid UserId,
    string? UserName,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    DateTime? FirstChangedAtUtc,
    string Reason,
    /// <summary>Its user still holds the report's lock in it.</summary>
    bool IsOpen);

public sealed record IncidentReviewEntryDto(
    Guid ReviewId,
    Guid SubmittedByUserId,
    string? SubmittedByName,
    DateTime SubmittedAtUtc,
    string Outcome,
    string OutcomeLabel,
    Guid? DecidedByUserId,
    string? DecidedByName,
    DateTime? DecidedAtUtc,
    bool IsSelfApproval,
    int NibrsErrorCount,
    int NibrsWarningCount,
    /// <summary>Null when the viewer may not read it, or there is none.</summary>
    string? Comments,
    bool CommentsHidden);

/// <summary>What the current user may do now, each with the reason when not (null when allowed).</summary>
public sealed record IncidentReviewActionsDto(
    bool CanSubmit, string? CannotSubmitReason,
    bool CanApproveNow,
    bool CanWithdraw,
    bool CanApprove, string? CannotApproveReason,
    bool CanReturn, string? CannotReturnReason,
    bool IsAuthor,
    /// <summary>Only an approval opens this draft: offer Submit, not Open (Open is refused with incident.review.required).</summary>
    bool OpenNeedsApproval,
    /// <summary>The report must be approved, or its pending review decided, before it closes (Close is refused).</summary>
    bool CloseNeedsApproval,
    /// <summary>
    /// The report is approved, so Modify asks why and starts an amendment (<c>POST /incidents/{id}/amendments</c>). False
    /// while this user holds it in an open amendment, whose lock they may simply take again. Not yet enforced (1.1 PR 3c):
    /// a plain lock on an approved report still works.
    /// </summary>
    bool ModifyNeedsAmendment,
    bool CanAmend, string? CannotAmendReason,
    /// <summary>
    /// Ask for the closed report to be reopened (1.1 PR 8, <c>POST /incidents/{id}/reopen-request</c>): for one of its
    /// writers who may not reopen reports. A holder of <c>incident.reopen</c> reopens it instead.
    /// </summary>
    bool CanRequestReopen, string? CannotRequestReopenReason,
    /// <summary>Withdraw the pending request: its requester only.</summary>
    bool CanWithdrawReopenRequest,
    /// <summary>Approve the pending request, which reopens the report: a holder of <c>incident.reopen</c> other than its requester.</summary>
    bool CanApproveReopenRequest, string? CannotApproveReopenRequestReason,
    /// <summary>Decline the pending request with a reason: a holder of <c>incident.reopen</c> other than its requester.</summary>
    bool CanDeclineReopenRequest, string? CannotDeclineReopenRequestReason,
    /// <summary>
    /// Write a supplement on the report now (post-MVP item 3, <c>POST /incidents/{id}/narratives</c> with asSupplement): the
    /// report is open or closed, and the agency's choice of who writes supplements admits this user. Asked of the command
    /// itself, as <c>GET /incidents/{id}/actions</c> asks it.
    /// </summary>
    bool CanWriteSupplement, string? CannotWriteSupplementReason);

public sealed class GetIncidentReviewValidator : AbstractValidator<GetIncidentReviewQuery>
{
    public GetIncidentReviewValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class GetIncidentReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    Domain.Abstractions.IModificationContext modificationContext,
    IUserLookupService users,
    IReportReviewerScope reviewerScope,
    IServiceProvider services)
    : IRequestHandler<GetIncidentReviewQuery, IncidentReviewDto>
{
    public async Task<IncidentReviewDto> Handle(GetIncidentReviewQuery request, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.AsNoTracking()
                           .FirstOrDefaultAsync(i => i.Id == request.IncidentId && i.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken)
                       ?? throw new InvalidOperationException("Incident not found.");

        var policy = await IncidentReviewSupport.GetPolicyAsync(db, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);
        var contributors = await IncidentReviewSupport.GetContributorsAsync(db, incident, cancellationToken);
        var authors = incident.AuthorsOf(contributors);
        var isWriter = incident.WritersOf(contributors).Contains(modificationContext.UserId);
        var me = modificationContext.UserId;
        var isAuthor = authors.Contains(me);
        // incident.write at a scope that covers the report (roadmap 1.3, PR 5), as submit, withdraw, amend and the reopen
        // request check it.
        var canWrite = await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.IncidentWrite, RecordTarget.Incident(incident.Id), cancellationToken);
        var canApprove = currentUser.HasPermission(Permissions.IncidentApprove);
        // Comments are for the people who must act on them: the report's authors, anyone who submitted one of its
        // rounds (as "Returned to me" lists them) and reviewers.
        var mayReadComments = isAuthor || canApprove || incident.Reviews.Any(r => r.SubmittedByUserId == me);

        var pending = incident.PendingReview;
        var live = !incident.IsDeleted && incident.Status is RecordStatus.Draft or RecordStatus.Open;
        var inScope = pending is not null && canApprove &&
                      await reviewerScope.MayReviewAsync(me, incident.AgencyId, authors, incident.CreatedAt, cancellationToken) &&
                      // As the approve and return commands check: incident.approve at a scope covering the report (1.3 PR 5).
                      await RecordScopeCheck.CoversAsync(db, Permissions.IncidentApprove, RecordTarget.Incident(incident.Id), cancellationToken);

        // Submit: a report already in the flow can always finish it; a draft that needs no approval is opened instead.
        string? cannotSubmit =
            !canWrite ? "You can't change incident reports."
            : !live ? "Only draft and open reports are reviewed."
            : incident.ReviewStatus == ReviewStatuses.Pending ? "The report is already waiting for review."
            : !ReviewStatuses.CanSubmitFrom(incident.ReviewStatus) ? "This report doesn't need review."
            : incident.ReviewStatus == ReviewStatuses.NotSubmitted && !policy.ApprovalRequired ? "This agency doesn't review incident reports; open it instead."
            : null;

        // Counted only where it can refuse the approval, as the approve command counts it.
        var nibrsBlocks = pending is not null && policy.BlocksOnNibrsErrors &&
                          (await IncidentReviewSupport.CountNibrsFindingsAsync(db, incident, cancellationToken)).Errors > 0;

        string? cannotApprove =
            pending is null ? "The report isn't waiting for review."
            : !live ? "Only draft and open reports are reviewed."
            : !canApprove ? "You can't approve incident reports."
            : isAuthor && !policy.AllowsSelfApproval ? "You wrote or changed this report, so someone else must approve it."
            : isAuthor && !isWriter ? "You submitted a report you didn't write, so someone else must approve it."
            : nibrsBlocks
                ? "The NIBRS check found errors, and this agency doesn't approve reports with NIBRS errors."
            : !inScope ? "You can't review reports for this author."
            : null;

        string? cannotReturn =
            pending is null ? "The report isn't waiting for review."
            : !live ? "Only draft and open reports are reviewed."
            : !canApprove ? "You can't return incident reports."
            : isAuthor ? "You wrote or changed this report. Withdraw it instead."
            : !inScope ? "You can't review reports for this author."
            : null;

        // Submit and approve: the command checks the reviewer scope against the authors the submit leaves, the
        // current ones plus this user as the submitter, so the button follows the same check.
        var canApproveNow = cannotSubmit is null && policy.AllowsSelfApproval && canApprove && isWriter &&
                            await reviewerScope.MayReviewAsync(me, incident.AgencyId, authors.Append(me).ToHashSet(), incident.CreatedAt, cancellationToken) &&
                            await RecordScopeCheck.CoversAsync(db, Permissions.IncidentApprove, RecordTarget.Incident(incident.Id), cancellationToken);

        var amending = incident.OpenAmendmentOf(me) is not null;
        string? cannotAmend =
            !incident.EditingNeedsAmendment ? "Only an approved report is amended."
            : !canWrite ? "You can't change incident reports."
            : incident.IsDeleted || incident.Status != RecordStatus.Open ? "Only an open report can be changed. Reopen it first."
            : amending ? "You are already changing this report in an amendment."
            : null;

        // Reopen on request (1.1 PR 8), as the commands decide it: incident.reopen at a scope that covers the report (1.3 PR 5).
        var canReopen = await RecordScopeCheck.HoldsForAsync(
            db, currentUser, Permissions.IncidentReopen, RecordTarget.Incident(incident.Id), cancellationToken);
        var pendingReopen = incident.PendingReopenRequest;
        var closed = !incident.IsDeleted && incident.Status == RecordStatus.Closed;
        // Every writer of the report, read only where it can decide the answer: not on every review read.
        IReadOnlyCollection<Guid> everyone = canWrite && closed && !canReopen && pendingReopen is null
            ? await IncidentReviewSupport.GetAllContributorsAsync(db, incident, cancellationToken)
            : [];
        string? cannotRequestReopen =
            !canWrite ? "You can't change incident reports."
            : !closed ? (incident.Status == RecordStatus.Archived && !incident.IsDeleted
                ? "Archived incidents are final and can't be reopened."
                : "Only closed incidents can be reopened.")
            : canReopen ? "You can reopen this report yourself."
            : pendingReopen is not null ? "A request to reopen this report is already waiting for a decision."
            : !incident.WritersOf(everyone).Contains(me) ? "Only someone who wrote or changed this report can ask for it to be reopened."
            : null;
        string? cannotDecideReopen =
            pendingReopen is null ? "No request to reopen this report is waiting for a decision."
            : !canReopen ? "You can't reopen incident reports."
            : pendingReopen.RequestedByUserId == me ? "You asked for this report to be reopened, so someone else decides."
            : null;
        // Approval reopens the report under the one-step reopen's rules: closed, and nobody else editing it.
        string? cannotApproveReopen =
            cannotDecideReopen
            ?? (!closed ? "Only closed incidents can be reopened."
                : incident.IsLocked && incident.LockedByUserId != me && !modificationContext.CanOverrideLocks
                  && incident.IsLockActive(await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken))
                    ? "This incident is being edited by another user. It can't be reopened until they release it."
                : null);

        // Write a supplement (post-MVP item 3): the command's own checks, on a context of their own, saving nothing.
        var writeSupplement = await Common.Actions.TransitionChecks.CheckSupplementAsync(services, currentUser, incident.Id, cancellationToken);

        var actions = new IncidentReviewActionsDto(
            CanSubmit: cannotSubmit is null, CannotSubmitReason: cannotSubmit,
            CanApproveNow: canApproveNow,
            CanWithdraw: pending is not null && canWrite && (me == incident.CreatedBy || me == pending.SubmittedByUserId),
            CanApprove: cannotApprove is null, CannotApproveReason: cannotApprove,
            CanReturn: cannotReturn is null, CannotReturnReason: cannotReturn,
            IsAuthor: isAuthor,
            OpenNeedsApproval: incident.OpenNeedsApproval(policy.ApprovalRequired),
            CloseNeedsApproval: incident.CloseNeedsApproval(policy.ApprovalRequired),
            ModifyNeedsAmendment: incident.EditingNeedsAmendment && !amending,
            CanAmend: cannotAmend is null, CannotAmendReason: cannotAmend,
            CanRequestReopen: cannotRequestReopen is null, CannotRequestReopenReason: cannotRequestReopen,
            CanWithdrawReopenRequest: pendingReopen is not null && canWrite && pendingReopen.RequestedByUserId == me,
            CanApproveReopenRequest: cannotApproveReopen is null, CannotApproveReopenRequestReason: cannotApproveReopen,
            CanDeclineReopenRequest: cannotDecideReopen is null, CannotDeclineReopenRequestReason: cannotDecideReopen,
            CanWriteSupplement: writeSupplement.Allowed, CannotWriteSupplementReason: writeSupplement.Allowed ? null : writeSupplement.Reason);

        var userIds = incident.Reviews.Select(r => r.SubmittedByUserId)
            .Concat(incident.Reviews.Where(r => r.DecidedByUserId.HasValue).Select(r => r.DecidedByUserId!.Value))
            .Concat(incident.ApprovedByUserId is { } a ? [a] : [])
            .Concat(incident.Amendments.Select(x => x.UserId))
            .Concat(incident.ReopenRequests.Select(x => x.RequestedByUserId))
            .Concat(incident.ReopenRequests.Where(x => x.DecidedByUserId.HasValue).Select(x => x.DecidedByUserId!.Value))
            .Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(userIds, incident.JurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): comments, amendment and reopen reasons as the caller may see them.
        var screen = (await Release.Pseudonyms.ScreenPseudonyms.LoadAsync(db, currentUser, [incident.Id], cancellationToken)).For(incident.Id);
        var history = incident.Reviews
            .OrderByDescending(r => r.SubmittedAtUtc)
            .Select(r => new IncidentReviewEntryDto(
                r.Id, r.SubmittedByUserId, NameOf(r.SubmittedByUserId), r.SubmittedAtUtc,
                r.Outcome, ReviewOutcomes.Label(r.Outcome),
                r.DecidedByUserId, NameOf(r.DecidedByUserId), r.DecidedAtUtc,
                r.IsSelfApproval, r.NibrsErrorCount, r.NibrsWarningCount,
                mayReadComments ? screen.Text(r.Comments) : null,
                CommentsHidden: !mayReadComments && r.Comments is not null))
            .ToList();

        return new IncidentReviewDto(
            incident.Id, incident.ReviewStatus, ReviewStatuses.Label(incident.ReviewStatus),
            policy.ApprovalRequired, policy.Mode,
            incident.ApprovedAtUtc, incident.ApprovedByUserId, NameOf(incident.ApprovedByUserId), incident.ApprovalWasSelf,
            pending?.Id, history, actions,
            policy.AmendmentMode, incident.ChangedAfterApproval,
            incident.Amendments
                .OrderByDescending(x => x.StartedAtUtc)
                .Select(x => new IncidentAmendmentDto(
                    x.Id, x.UserId, NameOf(x.UserId), x.StartedAtUtc, x.EndedAtUtc, x.FirstChangedAtUtc, screen.Text(x.Reason) ?? x.Reason,
                    IsOpen: !x.IsEnded && incident.LockedByUserId == x.UserId))
                .ToList(),
            pendingReopen?.Id,
            incident.ReopenRequests
                .OrderByDescending(x => x.RequestedAtUtc)
                .Select(x =>
                {
                    // A decline's reason is for the person who asked and for those who decide, as return comments are.
                    var mayRead = canReopen || x.RequestedByUserId == me;
                    return new IncidentReopenRequestDto(
                        x.Id, x.RequestedByUserId, NameOf(x.RequestedByUserId), x.RequestedAtUtc, screen.Text(x.Reason) ?? x.Reason,
                        x.Outcome, ReopenRequestOutcomes.Label(x.Outcome),
                        x.DecidedByUserId, NameOf(x.DecidedByUserId), x.DecidedAtUtc,
                        mayRead ? screen.Text(x.DeclineReason) : null,
                        DeclineReasonHidden: !mayRead && x.DeclineReason is not null);
                })
                .ToList());
    }
}
