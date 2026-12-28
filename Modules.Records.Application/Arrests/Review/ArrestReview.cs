using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Review;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Arrests.Review;

// Supervisor review of arrest reports (roadmap 1.1 PR 7, "Arrests" in Documents/specs/1.1-report-approval.md). Off by
// default: the agency adds Arrest to ReportApprovalRequired. The rules are on the aggregate (Arrest.Review.cs); these
// requests load the arrest, read the agency's settings, check the reviewer scope, and save. Arrest approval governs the
// arrest report as an RMS record only: nothing about booking, criminal-history reporting or magistration waits for it.

/// <summary>What the arrest review requests share: the agency's settings, the arrest, and its contributors.</summary>
public static class ArrestReviewSupport
{
    /// <summary>The agency's review settings for arrest reports, read now (never cached on the record).</summary>
    public static Task<ReportReviewPolicy> GetPolicyAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Arrest, cancellationToken);

    /// <summary>
    /// Everyone who changed the arrest since its last approval (or ever, if it was never approved), as the save-time freeze
    /// records them, and its arresting officer (post-MVP item 1, PR 2), who answers for it whoever typed it, whatever they
    /// changed. The arrest adds its creator and pending submitter to make its authors (<see cref="Arrest.AuthorsOf"/>).
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> GetContributorsAsync(IApplicationDbContext db, Arrest arrest, CancellationToken cancellationToken)
    {
        var since = arrest.ApprovedAtUtc;
        var contributors = await db.ArrestContributors.AsNoTracking()
            .Where(c => c.ArrestId == arrest.Id && (since == null || c.LastChangedAtUtc > since))
            .Select(c => c.UserId)
            .ToListAsync(cancellationToken);
        return [.. contributors.Union((await ArrestingOfficersAsync(db, [arrest.Id], cancellationToken)).Select(o => o.UserId))];
    }

    /// <summary>The arresting officer of each of <paramref name="arrestIds"/> that names one (post-MVP item 1, PR 2).</summary>
    internal static async Task<List<(Guid ArrestId, Guid UserId)>> ArrestingOfficersAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        var ids = arrestIds.ToList();
        var rows = await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Arrest && ids.Contains(o.OwnerId)
                        && o.Role == OfficerOfRecordRoles.Arresting && o.UserId != null)
            .Select(o => new { o.OwnerId, UserId = o.UserId!.Value })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(o => (o.OwnerId, o.UserId))];
    }

    /// <summary>
    /// The arrest in the user's jurisdiction that the user may see, tracked unless <paramref name="track"/> is false, or
    /// not found. The agency query filter keeps other agencies' out, and record restrictions apply as on the arrest page.
    /// </summary>
    public static async Task<Arrest> LoadAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid arrestId, CancellationToken cancellationToken, bool track = true)
    {
        var query = db.Arrests.WhereVisibleTo(db.Access);
        if (!track)
            query = query.AsNoTracking();
        return await query.FirstOrDefaultAsync(a => a.Id == arrestId && a.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken)
               ?? throw new InvalidOperationException("Arrest not found.");
    }

    /// <summary>
    /// No narrative of the arrest may be open for editing when it is submitted or approved, as for an incident report
    /// (<c>IncidentNarrativeGuard.EnsureNoReportNarrativeBeingEditedAsync</c>): once it waits for review the save-time
    /// freeze refuses that narrative's save, renewal and release alike, so its writer's text would be lost and the lock
    /// held until it lapses. A lock past the narrative lock timeout of the agency that took it counts as free. The refusal
    /// gives the title as <paramref name="currentUser"/> is shown it (roadmap 1.27).
    /// </summary>
    public static async Task EnsureNoNarrativeBeingEditedAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid arrestId, string verb, CancellationToken cancellationToken)
    {
        var locked = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Arrest && link.OwnerId == arrestId
                      // An affidavit's statement is no part of the report (post-MVP item 12, PR 2): it is written while the report is reviewed.
                      && !db.ArrestAffidavits.Any(a => a.NarrativeId == link.NarrativeId)
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                where narrative.LockedByUserId != null && narrative.LockedAtUtc != null
                select new { narrative.Id, narrative.Title, narrative.LockedAtUtc, narrative.LockedByAgencyId })
            .ToListAsync(cancellationToken);

        foreach (var n in locked)
        {
            var timeout = n.LockedByAgencyId is { } agencyId
                ? await LockTimeoutResolver.ResolveAsync(
                    db, agencyId,
                    ConfigurationKeys.NarrativeLockTimeoutSeconds,
                    ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds,
                    cancellationToken)
                : TimeSpan.FromSeconds(ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds);

            if (n.LockedAtUtc!.Value + timeout > DateTime.UtcNow)
            {
                var title = await ScreenPseudonyms.TitleAsync(db, currentUser, n.Id, n.Title, cancellationToken);
                throw new DomainException(
                    "arrest.review.narrative-being-edited",
                    $"The narrative \"{title}\" is being edited. Save or cancel it, then {verb} the arrest report.");
            }
        }
    }

    public static async Task EnsureInScopeAsync(
        IReportReviewerScope reviewerScope, Guid reviewerId, Arrest arrest, IReadOnlySet<Guid> authors, string verb, CancellationToken cancellationToken)
    {
        if (!await reviewerScope.MayReviewAsync(reviewerId, arrest.AgencyId, authors, arrest.CreatedAt, cancellationToken))
            throw new DomainException("arrest.review.out-of-scope", $"You can't {verb} arrest reports for this author.");
    }
}

// ---- Submit ----

/// <summary>
/// Submits an arrest report for supervisor review (1.1 PR 7). From NotSubmitted, Returned or Amended whatever the
/// agency's setting says now; a draft that needs no review is opened instead. <paramref name="ApproveNow"/> approves in
/// the same action, for a writer who holds <c>arrest.approve</c> where the agency allows self-approval.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SubmitArrestForReviewCommand(Guid ArrestId, bool ApproveNow = false) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class SubmitArrestForReviewValidator : AbstractValidator<SubmitArrestForReviewCommand>
{
    public SubmitArrestForReviewValidator() => RuleFor(x => x.ArrestId).NotEmpty();
}

public sealed class SubmitArrestForReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    ILifecyclePolicy<Arrest> lifecyclePolicy,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<SubmitArrestForReviewCommand, Guid>
{
    public async Task<Guid> Handle(SubmitArrestForReviewCommand request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken);
        var policy = await ArrestReviewSupport.GetPolicyAsync(db, arrest.AgencyId, cancellationToken);

        if (request.ApproveNow && !(policy.AllowsSelfApproval && currentUser.HasPermission(Permissions.ArrestApprove)))
        {
            throw new DomainException(
                "arrest.review.self-approval",
                policy.AllowsSelfApproval
                    ? "You can't approve arrest reports. Submit it for someone else to review."
                    : "This agency doesn't let authors approve their own arrest reports. Submit it for someone else to review.");
        }
        // Approving is arrest.approve's, at a scope that covers the arrest (roadmap 1.3, PR 5); the pipeline checked arrest.write's.
        if (request.ApproveNow)
            await RecordScopeCheck.EnsureCoversAsync(db, Permissions.ArrestApprove, [RecordTarget.Arrest(arrest.Id)], cancellationToken);

        // A draft that needs no review is opened instead; an arrest already in the flow can always finish it.
        if (arrest.ReviewStatus == ReviewStatuses.NotSubmitted && !policy.ApprovalRequired)
        {
            throw new DomainException(
                "arrest.review.not-required",
                "This agency doesn't review arrest reports. Open the arrest instead.");
        }

        await ArrestReviewSupport.EnsureNoNarrativeBeingEditedAsync(db, currentUser, arrest.Id, "submit", cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, arrest.AgencyId, cancellationToken);
        var review = arrest.SubmitForReview(modificationContext, lockTimeout);

        if (request.ApproveNow)
        {
            var contributors = await ArrestReviewSupport.GetContributorsAsync(db, arrest, cancellationToken);
            await ArrestReviewSupport.EnsureInScopeAsync(reviewerScope, modificationContext.UserId, arrest, arrest.AuthorsOf(contributors), "approve", cancellationToken);
            // Only someone who wrote the arrest approves it in one action; the aggregate refuses a submitter who didn't.
            arrest.ApproveReport(review.Id, modificationContext, policy, lifecyclePolicy, contributors, note: null);
        }

        await db.SaveChangesAsync(cancellationToken);
        return review.Id;
    }
}

// ---- Withdraw ----

/// <summary>Takes back an arrest report's pending submission (1.1 PR 7): by its creator or its submitter.</summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record WithdrawArrestReviewCommand(Guid ArrestId, Guid ReviewId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class WithdrawArrestReviewValidator : AbstractValidator<WithdrawArrestReviewCommand>
{
    public WithdrawArrestReviewValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
    }
}

public sealed class WithdrawArrestReviewHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext)
    : IRequestHandler<WithdrawArrestReviewCommand>
{
    public async Task Handle(WithdrawArrestReviewCommand request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken);
        arrest.WithdrawReview(request.ReviewId, modificationContext);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- Approve ----

/// <summary>
/// Approves an arrest report's pending submission <paramref name="ReviewId"/> (1.1 PR 7). A draft arrest is opened by it.
/// Refused for its authors unless the agency allows self-approval, outside the reviewer's scope, and for a stale
/// submission. It does not finalize the arrest.
/// </summary>
[RequiresPermission(Permissions.ArrestApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record ApproveArrestReportCommand(
    Guid ArrestId, Guid ReviewId, [property: AuditRedact(AuditMask.FreeText)] string? Note = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class ApproveArrestReportValidator : AbstractValidator<ApproveArrestReportCommand>
{
    public ApproveArrestReportValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Note)
            .Must(n => n is null || n.Trim().Length <= ReportReviewRules.MaxCommentsLength)
            .WithMessage($"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ApproveArrestReportHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    ILifecyclePolicy<Arrest> lifecyclePolicy,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<ApproveArrestReportCommand>
{
    public async Task Handle(ApproveArrestReportCommand request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken);
        var policy = await ArrestReviewSupport.GetPolicyAsync(db, arrest.AgencyId, cancellationToken);
        var contributors = await ArrestReviewSupport.GetContributorsAsync(db, arrest, cancellationToken);
        await ArrestReviewSupport.EnsureInScopeAsync(reviewerScope, modificationContext.UserId, arrest, arrest.AuthorsOf(contributors), "review", cancellationToken);
        // None can be locked while it waits, but a stale lock from before the submit could remain.
        await ArrestReviewSupport.EnsureNoNarrativeBeingEditedAsync(db, currentUser, arrest.Id, "approve", cancellationToken);

        arrest.ApproveReport(request.ReviewId, modificationContext, policy, lifecyclePolicy, contributors, request.Note);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- Return ----

/// <summary>Returns an arrest report's pending submission to its authors with what they must fix (1.1 PR 7).</summary>
[RequiresPermission(Permissions.ArrestApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record ReturnArrestReportCommand(
    Guid ArrestId, Guid ReviewId, [property: AuditRedact(AuditMask.FreeText)] string Comments) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class ReturnArrestReportValidator : AbstractValidator<ReturnArrestReportCommand>
{
    public ReturnArrestReportValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Comments)
            .Must(c => !string.IsNullOrWhiteSpace(c)).WithMessage("Say what the author must fix before the arrest report can be approved.")
            .Must(c => c is null || c.Trim().Length <= ReportReviewRules.MaxCommentsLength)
            .WithMessage($"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ReturnArrestReportHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, IReportReviewerScope reviewerScope)
    : IRequestHandler<ReturnArrestReportCommand>
{
    public async Task Handle(ReturnArrestReportCommand request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken);
        var contributors = await ArrestReviewSupport.GetContributorsAsync(db, arrest, cancellationToken);
        await ArrestReviewSupport.EnsureInScopeAsync(reviewerScope, modificationContext.UserId, arrest, arrest.AuthorsOf(contributors), "review", cancellationToken);

        arrest.ReturnReport(request.ReviewId, modificationContext, contributors, request.Comments);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- The review read ----

/// <summary>An arrest report's review: its state, history and what the current user may do (1.1 PR 7).</summary>
public sealed record ArrestReviewDto(
    Guid ArrestId,
    string ReviewStatus,
    string ReviewStatusLabel,
    /// <summary>The agency reviews arrest reports now (<c>ReportApprovalRequired</c> includes Arrest; off by default).</summary>
    bool ApprovalRequired,
    string ApprovalMode,
    /// <summary>What a change to an approved arrest needs: one of <c>ReportAmendmentModes</c>.</summary>
    string AmendmentMode,
    DateTime? ApprovedAtUtc,
    Guid? ApprovedByUserId,
    string? ApprovedByName,
    bool ApprovalWasSelf,
    Guid? PendingReviewId,
    IReadOnlyList<ArrestReviewEntryDto> History,
    ArrestReviewActionsDto Actions,
    /// <summary>A change was saved in an amendment since the last approval: "changed after approval" (#501).</summary>
    bool ChangedAfterApproval,
    /// <summary>Every amendment of the approved arrest report, newest first (#501).</summary>
    IReadOnlyList<ArrestAmendmentDto> Amendments);

/// <summary>An approved arrest report taken for editing (#501): who, when and why, and whether anything was changed in it.</summary>
public sealed record ArrestAmendmentDto(
    Guid AmendmentId,
    Guid UserId,
    string? UserName,
    DateTime StartedAtUtc,
    DateTime? EndedAtUtc,
    DateTime? FirstChangedAtUtc,
    string Reason,
    /// <summary>Its user still holds the arrest's lock in it.</summary>
    bool IsOpen);

public sealed record ArrestReviewEntryDto(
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
    /// <summary>Null when the viewer may not read it, or there is none.</summary>
    string? Comments,
    bool CommentsHidden);

/// <summary>What the current user may do now, each with the reason when not (null when allowed).</summary>
public sealed record ArrestReviewActionsDto(
    bool CanSubmit, string? CannotSubmitReason,
    bool CanApproveNow,
    bool CanWithdraw,
    bool CanApprove, string? CannotApproveReason,
    bool CanReturn, string? CannotReturnReason,
    bool IsAuthor,
    /// <summary>Only an approval opens this draft: offer Submit, not Open (Open is refused with arrest.review.required).</summary>
    bool OpenNeedsApproval,
    /// <summary>The arrest must be approved, or its pending review decided, before it is closed or finalized.</summary>
    bool CloseNeedsApproval,
    /// <summary>
    /// The arrest report is approved, so Modify asks why and starts an amendment (<c>POST /arrests/{id}/amendments</c>);
    /// a plain lock is refused (<c>arrest.amendment.required</c>). False while this user holds it in an open amendment,
    /// whose lock they may simply take again.
    /// </summary>
    bool ModifyNeedsAmendment,
    bool CanAmend, string? CannotAmendReason);

/// <summary>
/// An arrest report's review (1.1 PR 7): where it stands, its history, and what the current user may do. Return comments
/// and approval notes go only to its authors, those who submitted it and holders of <c>arrest.approve</c>.
/// </summary>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestReviewQuery(Guid ArrestId) : IRequest<ArrestReviewDto>;

public sealed class GetArrestReviewValidator : AbstractValidator<GetArrestReviewQuery>
{
    public GetArrestReviewValidator() => RuleFor(x => x.ArrestId).NotEmpty();
}

public sealed class GetArrestReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext,
    IUserLookupService users,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<GetArrestReviewQuery, ArrestReviewDto>
{
    public async Task<ArrestReviewDto> Handle(GetArrestReviewQuery request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken, track: false);
        var policy = await ArrestReviewSupport.GetPolicyAsync(db, arrest.AgencyId, cancellationToken);
        var contributors = await ArrestReviewSupport.GetContributorsAsync(db, arrest, cancellationToken);
        var authors = arrest.AuthorsOf(contributors);
        var me = modificationContext.UserId;
        var isWriter = arrest.WritersOf(contributors).Contains(me);
        var isAuthor = authors.Contains(me);
        // arrest.write at a scope that covers the arrest (roadmap 1.3, PR 5), as submit and withdraw check it.
        var canWrite = await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.ArrestWrite, RecordTarget.Arrest(arrest.Id), cancellationToken);
        var canApprove = currentUser.HasPermission(Permissions.ArrestApprove);
        // Comments are for the people who must act on them: the authors, anyone who submitted one of its rounds, reviewers.
        var mayReadComments = isAuthor || canApprove || arrest.Reviews.Any(r => r.SubmittedByUserId == me);

        var pending = arrest.PendingReview;
        var live = !arrest.IsDeleted && arrest.Status is RecordStatus.Draft or RecordStatus.Open;
        var inScope = pending is not null && canApprove &&
                      await reviewerScope.MayReviewAsync(me, arrest.AgencyId, authors, arrest.CreatedAt, cancellationToken) &&
                      // As the approve and return commands check: arrest.approve at a scope covering the arrest (1.3 PR 5).
                      await RecordScopeCheck.CoversAsync(db, Permissions.ArrestApprove, RecordTarget.Arrest(arrest.Id), cancellationToken);

        string? cannotSubmit =
            !canWrite ? "You can't change arrests."
            : !live ? "Only draft and open arrests are reviewed."
            : arrest.ReviewStatus == ReviewStatuses.Pending ? "The arrest report is already waiting for review."
            : !Arrest.CanSubmitFrom(arrest.ReviewStatus) ? "This arrest report doesn't need review."
            : arrest.ReviewStatus == ReviewStatuses.NotSubmitted && !policy.ApprovalRequired ? "This agency doesn't review arrest reports; open it instead."
            : null;

        string? cannotApprove =
            pending is null ? "The arrest report isn't waiting for review."
            : !live ? "Only draft and open arrests are reviewed."
            : !canApprove ? "You can't approve arrest reports."
            : isAuthor && !policy.AllowsSelfApproval ? "You wrote or changed this arrest report, so someone else must approve it."
            : isAuthor && !isWriter ? "You submitted an arrest report you didn't write, so someone else must approve it."
            : !inScope ? "You can't review arrest reports for this author."
            : null;

        string? cannotReturn =
            pending is null ? "The arrest report isn't waiting for review."
            : !live ? "Only draft and open arrests are reviewed."
            : !canApprove ? "You can't return arrest reports."
            : isAuthor ? "You wrote or changed this arrest report. Withdraw it instead."
            : !inScope ? "You can't review arrest reports for this author."
            : null;

        // Submit and approve: the command checks the scope against the authors the submit leaves (this user as submitter).
        var canApproveNow = cannotSubmit is null && policy.AllowsSelfApproval && canApprove && isWriter &&
                            await reviewerScope.MayReviewAsync(me, arrest.AgencyId, authors.Append(me).ToHashSet(), arrest.CreatedAt, cancellationToken) &&
                            await RecordScopeCheck.CoversAsync(db, Permissions.ArrestApprove, RecordTarget.Arrest(arrest.Id), cancellationToken);

        var amending = arrest.OpenAmendmentOf(me) is not null;
        string? cannotAmend =
            !arrest.EditingNeedsAmendment ? "Only an approved arrest report is amended."
            : !canWrite ? "You can't change arrests."
            : arrest.IsDeleted || arrest.Status != RecordStatus.Open ? "Only an open arrest can be changed."
            : amending ? "You are already changing this arrest report in an amendment."
            : null;

        var actions = new ArrestReviewActionsDto(
            CanSubmit: cannotSubmit is null, CannotSubmitReason: cannotSubmit,
            CanApproveNow: canApproveNow,
            CanWithdraw: pending is not null && live && canWrite && (me == arrest.CreatedBy || me == pending.SubmittedByUserId),
            CanApprove: cannotApprove is null, CannotApproveReason: cannotApprove,
            CanReturn: cannotReturn is null, CannotReturnReason: cannotReturn,
            IsAuthor: isAuthor,
            OpenNeedsApproval: arrest.OpenNeedsApproval(policy.ApprovalRequired),
            CloseNeedsApproval: arrest.CloseNeedsApproval(policy.ApprovalRequired),
            ModifyNeedsAmendment: arrest.EditingNeedsAmendment && !amending,
            CanAmend: cannotAmend is null, CannotAmendReason: cannotAmend);

        var userIds = arrest.Reviews.Select(r => r.SubmittedByUserId)
            .Concat(arrest.Reviews.Where(r => r.DecidedByUserId.HasValue).Select(r => r.DecidedByUserId!.Value))
            .Concat(arrest.ApprovedByUserId is { } a ? [a] : [])
            .Concat(arrest.Amendments.Select(x => x.UserId))
            .Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(userIds, arrest.JurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27; the owner's ruling of 24 December 2026): comments and amendment reasons as the caller may
        // see them, under the incidents the arrest is on, as its narratives are.
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(db, InvolvementOwnerTypes.Arrest, arrest.Id, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken)).For(incidents);
        var history = arrest.Reviews
            .OrderByDescending(r => r.SubmittedAtUtc)
            .Select(r => new ArrestReviewEntryDto(
                r.Id, r.SubmittedByUserId, NameOf(r.SubmittedByUserId), r.SubmittedAtUtc,
                r.Outcome, ReviewOutcomes.Label(r.Outcome),
                r.DecidedByUserId, NameOf(r.DecidedByUserId), r.DecidedAtUtc, r.IsSelfApproval,
                mayReadComments ? screen.Text(r.Comments) : null,
                CommentsHidden: !mayReadComments && r.Comments is not null))
            .ToList();

        return new ArrestReviewDto(
            arrest.Id, arrest.ReviewStatus, ReviewStatuses.Label(arrest.ReviewStatus),
            policy.ApprovalRequired, policy.Mode, policy.AmendmentMode,
            arrest.ApprovedAtUtc, arrest.ApprovedByUserId, NameOf(arrest.ApprovedByUserId), arrest.ApprovalWasSelf,
            pending?.Id, history, actions,
            arrest.ChangedAfterApproval,
            arrest.Amendments
                .OrderByDescending(x => x.StartedAtUtc)
                .Select(x => new ArrestAmendmentDto(
                    x.Id, x.UserId, NameOf(x.UserId), x.StartedAtUtc, x.EndedAtUtc, x.FirstChangedAtUtc, screen.Text(x.Reason) ?? x.Reason,
                    IsOpen: !x.IsEnded && arrest.LockedByUserId == x.UserId))
                .ToList());
    }
}

// ---- The queues ----

/// <summary>One arrest report in a review queue (1.1 PR 7).</summary>
public sealed record ArrestReviewQueueItemDto(
    Guid ArrestId,
    long RecordNumber,
    string ArrestNum,
    DateTime? ArrestedAtUtc,
    string RecordStatus,
    Guid ReviewId,
    Guid CreatedByUserId,
    string? CreatedByName,
    Guid SubmittedByUserId,
    string? SubmittedByName,
    DateTime SubmittedAtUtc,
    Guid? ReturnedByUserId,
    string? ReturnedByName,
    DateTime? ReturnedAtUtc,
    string? ReturnComments) : IAuditSubject
{
    /// <summary>The arrest, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Arrest, ArrestId, RecordNumber);
}

/// <summary>
/// Arrest reports waiting for review that the current user may decide, in their agency, oldest first: not one they wrote
/// or changed (unless the agency allows self-approval and they wrote it), and not deleted.
/// </summary>
[ScopeCheckedInHandler("Lists only the arrests the approver's arrest.approve scope covers.")]
[RequiresPermission(Permissions.ArrestApprove)]
[Audited(AuditKind.List)]
public sealed record GetArrestsAwaitingReviewQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<ArrestReviewQueueItemDto>>;

/// <summary>Arrest reports returned to the current user (as creator, the submitter of the returned round or arresting officer), newest return first.</summary>
[ScopeCheckedInHandler("Lists only the arrests the user's arrest.write scope covers.")]
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.List)]
public sealed record GetArrestsReturnedToMeQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<ArrestReviewQueueItemDto>>;

public sealed class GetArrestsAwaitingReviewValidator : AbstractValidator<GetArrestsAwaitingReviewQuery>
{
    public GetArrestsAwaitingReviewValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetArrestsReturnedToMeValidator : AbstractValidator<GetArrestsReturnedToMeQuery>
{
    public GetArrestsReturnedToMeValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetArrestsAwaitingReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<GetArrestsAwaitingReviewQuery, PagedResult<ArrestReviewQueueItemDto>>
{
    public async Task<PagedResult<ArrestReviewQueueItemDto>> Handle(GetArrestsAwaitingReviewQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var agencyId = tenantProvider.GetAgencyId();
        var policy = await ArrestReviewSupport.GetPolicyAsync(db, agencyId, cancellationToken);

        // The tenant, agency and soft-delete filters apply, WhereVisibleTo keeps restricted arrests to those who may see
        // them, and the agency is named so a jurisdiction-wide user never sees another agency's queue. The pending row is
        // in the arrest's owned history, which EF can't page over, so the short list is read and paged in memory.
        // Only the arrests the approver's arrest.approve reaches (roadmap 1.3, PR 5).
        var candidates = await db.Arrests.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.ArrestApprove), a => a.Id, a => a.OwningUnitId)
            .Where(a => a.JurisdictionId == tenantProvider.GetJurisdictionId() && a.AgencyId == agencyId)
            .Where(a => a.ReviewStatus == ReviewStatuses.Pending && (a.Status == RecordStatus.Draft || a.Status == RecordStatus.Open))
            .ToListAsync(cancellationToken);

        var ids = candidates.Select(a => a.Id).ToList();
        var contributions = await db.ArrestContributors.AsNoTracking()
            .Where(c => ids.Contains(c.ArrestId))
            .Select(c => new { c.ArrestId, c.UserId, c.LastChangedAtUtc })
            .ToListAsync(cancellationToken);
        // Each arrest's arresting officer counts among its contributors, as GetContributorsAsync reads them.
        var arresting = (await ArrestReviewSupport.ArrestingOfficersAsync(db, ids, cancellationToken)).ToLookup(o => o.ArrestId, o => o.UserId);

        var rows = new List<(Arrest Arrest, ArrestReview Review)>();
        foreach (var arrest in candidates)
        {
            if (arrest.PendingReview is not { } review)
                continue;
            var contributors = contributions
                .Where(c => c.ArrestId == arrest.Id && (arrest.ApprovedAtUtc == null || c.LastChangedAtUtc > arrest.ApprovedAtUtc))
                .Select(c => c.UserId).Union(arresting[arrest.Id]).ToList();
            var authors = arrest.AuthorsOf(contributors);
            // As the approve command decides: an author only under self-approval, and then only one who wrote it.
            if (authors.Contains(me) && (!policy.AllowsSelfApproval || !arrest.WritersOf(contributors).Contains(me)))
                continue;
            if (!await reviewerScope.MayReviewAsync(me, agencyId, authors, arrest.CreatedAt, cancellationToken))
                continue;
            rows.Add((arrest, review));
        }

        var ordered = rows.OrderBy(r => r.Review.SubmittedAtUtc).ThenBy(r => r.Arrest.RecordNumber).ToList();
        return await ArrestReviewQueueReader.ReadAsync(db, currentUser, ordered, request.PageNumber, request.PageSize, users, tenantProvider.GetJurisdictionId(), returned: false, cancellationToken);
    }
}

public sealed class GetArrestsReturnedToMeHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<GetArrestsReturnedToMeQuery, PagedResult<ArrestReviewQueueItemDto>>
{
    public async Task<PagedResult<ArrestReviewQueueItemDto>> Handle(GetArrestsReturnedToMeQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        // The arrests the user is the arresting officer of (post-MVP item 1, PR 2), who answers for the arrest as its writer does.
        var arrestingOf = db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Arrest && o.Role == OfficerOfRecordRoles.Arresting && o.UserId == me)
            .Select(o => o.OwnerId);
        // Only the arrests the user's arrest.write reaches (roadmap 1.3, PR 5): one they could not resubmit is not theirs to fix.
        var returned = await db.Arrests.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.ArrestWrite), a => a.Id, a => a.OwningUnitId)
            .Where(a => a.JurisdictionId == tenantProvider.GetJurisdictionId() && a.AgencyId == tenantProvider.GetAgencyId())
            // Only arrests that can still be resubmitted.
            .Where(a => a.ReviewStatus == ReviewStatuses.Returned && (a.Status == RecordStatus.Draft || a.Status == RecordStatus.Open))
            .Where(a => a.CreatedBy == me || a.Reviews.Any(r => r.SubmittedByUserId == me) || arrestingOf.Contains(a.Id))
            .ToListAsync(cancellationToken);
        var returnedIds = returned.Select(a => a.Id).ToList();
        var arrestingIds = (await arrestingOf.Where(id => returnedIds.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();

        // The latest returned submission is the one being answered.
        var rows = returned
            .Select(a => (Arrest: a, Review: a.Reviews.Where(r => r.Outcome == ReviewOutcomes.Returned).MaxBy(r => r.SubmittedAtUtc)))
            .Where(x => x.Review is not null
                        && (x.Arrest.CreatedBy == me || x.Review.SubmittedByUserId == me || arrestingIds.Contains(x.Arrest.Id)))
            .Select(x => (x.Arrest, x.Review!))
            .OrderByDescending(x => x.Item2.DecidedAtUtc).ThenBy(x => x.Arrest.RecordNumber)
            .ToList();

        return await ArrestReviewQueueReader.ReadAsync(db, currentUser, rows, request.PageNumber, request.PageSize, users, tenantProvider.GetJurisdictionId(), returned: true, cancellationToken);
    }
}

internal static class ArrestReviewQueueReader
{
    public static async Task<PagedResult<ArrestReviewQueueItemDto>> ReadAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser,
        IReadOnlyList<(Arrest Arrest, ArrestReview Review)> ordered, int pageNumber, int pageSize, IUserLookupService users,
        Guid jurisdictionId, bool returned, CancellationToken cancellationToken)
    {
        // As ListPaging: a page past the last reads the last page.
        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var ids = items.SelectMany(x => new[] { x.Arrest.CreatedBy, x.Review.SubmittedByUserId })
            .Concat(items.Where(x => x.Review.DecidedByUserId.HasValue).Select(x => x.Review.DecidedByUserId!.Value))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(ids, jurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): the comments, which only a returned report's row has, as the arrest's own review shows them.
        var incidents = await PrintPseudonyms.IncidentsOfArrestsAsync(
            db, returned ? items.Select(x => x.Arrest.Id).ToList() : [], cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents.Values.SelectMany(x => x).Cast<Guid?>(), cancellationToken);

        var dtos = items.Select(x => new ArrestReviewQueueItemDto(
            x.Arrest.Id, x.Arrest.RecordNumber, x.Arrest.ArrestNum, x.Arrest.ArrestedAtUtc, x.Arrest.Status.ToString(),
            x.Review.Id, x.Arrest.CreatedBy, NameOf(x.Arrest.CreatedBy), x.Review.SubmittedByUserId, NameOf(x.Review.SubmittedByUserId),
            x.Review.SubmittedAtUtc,
            returned ? x.Review.DecidedByUserId : null, returned ? NameOf(x.Review.DecidedByUserId) : null,
            returned ? x.Review.DecidedAtUtc : null,
            returned ? screens.For(incidents[x.Arrest.Id].Cast<Guid?>()).Text(x.Review.Comments) : null)).ToList();

        return new PagedResult<ArrestReviewQueueItemDto>(dtos, total, page, pageSize);
    }
}
