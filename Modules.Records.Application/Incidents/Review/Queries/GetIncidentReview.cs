using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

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
    IReadOnlyList<IncidentAmendmentDto> Amendments);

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
    bool CanAmend, string? CannotAmendReason);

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
    IReportReviewerScope reviewerScope)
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
        var canWrite = currentUser.HasPermission(Permissions.IncidentWrite);
        var canApprove = currentUser.HasPermission(Permissions.IncidentApprove);
        // Comments are for the people who must act on them: the report's authors, anyone who submitted one of its
        // rounds (as "Returned to me" lists them) and reviewers.
        var mayReadComments = isAuthor || canApprove || incident.Reviews.Any(r => r.SubmittedByUserId == me);

        var pending = incident.PendingReview;
        var live = !incident.IsDeleted && incident.Status is RecordStatus.Draft or RecordStatus.Open;
        var inScope = pending is not null && canApprove &&
                      await reviewerScope.MayReviewAsync(me, incident.AgencyId, authors, incident.CreatedAt, cancellationToken);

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
                            await reviewerScope.MayReviewAsync(me, incident.AgencyId, authors.Append(me).ToHashSet(), incident.CreatedAt, cancellationToken);

        var amending = incident.OpenAmendmentOf(me) is not null;
        string? cannotAmend =
            !incident.EditingNeedsAmendment ? "Only an approved report is amended."
            : !canWrite ? "You can't change incident reports."
            : incident.IsDeleted || incident.Status != RecordStatus.Open ? "Only an open report can be changed. Reopen it first."
            : amending ? "You are already changing this report in an amendment."
            : null;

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
            CanAmend: cannotAmend is null, CannotAmendReason: cannotAmend);

        var userIds = incident.Reviews.Select(r => r.SubmittedByUserId)
            .Concat(incident.Reviews.Where(r => r.DecidedByUserId.HasValue).Select(r => r.DecidedByUserId!.Value))
            .Concat(incident.ApprovedByUserId is { } a ? [a] : [])
            .Concat(incident.Amendments.Select(x => x.UserId))
            .Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(userIds, incident.JurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        var history = incident.Reviews
            .OrderByDescending(r => r.SubmittedAtUtc)
            .Select(r => new IncidentReviewEntryDto(
                r.Id, r.SubmittedByUserId, NameOf(r.SubmittedByUserId), r.SubmittedAtUtc,
                r.Outcome, ReviewOutcomes.Label(r.Outcome),
                r.DecidedByUserId, NameOf(r.DecidedByUserId), r.DecidedAtUtc,
                r.IsSelfApproval, r.NibrsErrorCount, r.NibrsWarningCount,
                mayReadComments ? r.Comments : null,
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
                    x.Id, x.UserId, NameOf(x.UserId), x.StartedAtUtc, x.EndedAtUtc, x.FirstChangedAtUtc, x.Reason,
                    IsOpen: !x.IsEnded && incident.LockedByUserId == x.UserId))
                .ToList());
    }
}
