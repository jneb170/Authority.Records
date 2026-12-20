using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Incidents.Review.Supplements;

// Supplement review (roadmap 1.1 PR 6, "Supplements" in Documents/specs/1.1-report-approval.md): a supplement, written
// on the incident or the case page (post-MVP item 3), is submitted, approved or returned as its report is, with its own history on its link. The rules
// are on the link (NarrativeLink.SupplementReview.cs); these requests load it, check who may act, and save.

/// <summary>The incident and the supplement's link these requests act on.</summary>
internal static class SupplementReviewSupport
{
    /// <summary>The report doesn't close or archive while one of its supplements waits for review (1.1 PR 6).</summary>
    public static async Task EnsureNonePendingAsync(IApplicationDbContext db, Guid incidentId, string becoming, CancellationToken cancellationToken)
    {
        if (await db.NarrativeLinks.AsNoTracking().AnyAsync(l =>
                l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId &&
                l.IsSupplement && l.ReviewStatus == ReviewStatuses.Pending, cancellationToken))
        {
            throw new DomainException("incident.supplement.pending",
                $"A supplement on this report is waiting for review, so it can't be {becoming} until the supplement is approved, returned or withdrawn.");
        }
    }

    /// <summary>
    /// The incident (read only; the agency query filter keeps other agencies' out) and the supplement's link to it,
    /// tracked, or not found: a narrative of the report itself is reviewed with the report.
    /// </summary>
    public static async Task<(Incident Incident, NarrativeLink Link)> LoadAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid incidentId, Guid narrativeId, CancellationToken cancellationToken)
    {
        var incident = await db.Incidents.AsNoTracking()
                           .FirstOrDefaultAsync(i => i.Id == incidentId && i.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken)
                       ?? throw new InvalidOperationException("Incident not found.");
        var link = await db.NarrativeLinks
                       .FirstOrDefaultAsync(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId &&
                                                 l.NarrativeId == narrativeId && l.IsSupplement, cancellationToken)
                   ?? throw new InvalidOperationException("Supplement not found.");
        return (incident, link);
    }

    /// <summary>A supplement is reviewed only on a report that is still part of the record, and only while it exists.</summary>
    public static async Task EnsureReviewableAsync(IApplicationDbContext db, Incident incident, NarrativeLink link, CancellationToken cancellationToken)
    {
        if (incident.IsDeleted || incident.Status is RecordStatus.Voided or RecordStatus.Archived)
            throw new DomainException("supplement.review.status",
                $"Supplements on a {(incident.IsDeleted ? "deleted" : incident.Status.ToString().ToLowerInvariant())} report aren't reviewed.");

        var narrativeDeleted = await db.Narratives.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.Id == link.NarrativeId).Select(n => n.IsDeleted).FirstOrDefaultAsync(cancellationToken);
        if (narrativeDeleted)
            throw new DomainException("supplement.review.deleted", "This supplement has been deleted.");
    }

    public static async Task<bool> AllowsSelfApprovalAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Supplement, cancellationToken)).AllowsSelfApproval;
}

// ---- Submit ----

/// <summary>
/// Submits a supplement for review (1.1 PR 6). By one of its writers, or a holder of <c>case.supervise</c>; from
/// NotSubmitted or Returned whatever the agency's setting says now. Its text can't change until it is decided or withdrawn.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SubmitSupplementForReviewCommand(Guid IncidentId, Guid NarrativeId) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId), RecordTarget.Narrative(NarrativeId)];
}

public sealed class SubmitSupplementForReviewValidator : AbstractValidator<SubmitSupplementForReviewCommand>
{
    public SubmitSupplementForReviewValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.NarrativeId).NotEmpty();
    }
}

public sealed class SubmitSupplementForReviewHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IModificationContext modificationContext, IAgencyModules modules)
    : IRequestHandler<SubmitSupplementForReviewCommand, Guid>
{
    public async Task<Guid> Handle(SubmitSupplementForReviewCommand request, CancellationToken cancellationToken)
    {
        if (!db.Access.CanReadIncidents)
            throw PermissionRefusal.For(modules, db.Access.AgencyId, Permissions.IncidentRead);

        var (incident, link) = await SupplementReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, request.NarrativeId, cancellationToken);
        await SupplementReviewSupport.EnsureReviewableAsync(db, incident, link, cancellationToken);

        var me = modificationContext.UserId;
        // A supervisor's override reaches only as far as their case.supervise does (roadmap 1.3, PR 5).
        if (!link.SupplementWritersOf().Contains(me)
            && !await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Incident(incident.Id), cancellationToken))
            throw new DomainException("supplement.review.submit-denied",
                "Only the supplement's author, someone who changed it, or a supervisor can submit it for review.");

        link.EnsureCanSubmitSupplement();

        // Tracked so the submitter's own lock (or an expired lock) is released with the submission, as for a report.
        var narrative = await db.Narratives.FirstOrDefaultAsync(n => n.Id == link.NarrativeId, cancellationToken)
            ?? throw new InvalidOperationException("Supplement not found.");
        if (string.IsNullOrWhiteSpace(narrative.Content))
            throw new DomainException("supplement.review.empty", "Write the supplement before you submit it for review.");

        // As for a report: not while someone else has it open for editing, whose unsaved text would then be refused.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, narrative.LockedByAgencyId ?? tenantProvider.GetAgencyId(),
            ConfigurationKeys.NarrativeLockTimeoutSeconds, ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds, cancellationToken);
        narrative.ReleaseLockOnReviewSubmit(me, lockTimeout);

        var review = link.SubmitSupplementForReview(me);
        await db.SaveChangesAsync(cancellationToken);
        return review.Id;
    }
}

// ---- Withdraw ----

/// <summary>Takes back a supplement's pending submission (1.1 PR 6): by its creator or its submitter.</summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record WithdrawSupplementReviewCommand(Guid IncidentId, Guid NarrativeId, Guid ReviewId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId), RecordTarget.Narrative(NarrativeId)];
}

public sealed class WithdrawSupplementReviewValidator : AbstractValidator<WithdrawSupplementReviewCommand>
{
    public WithdrawSupplementReviewValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.NarrativeId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
    }
}

public sealed class WithdrawSupplementReviewHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, IAgencyModules modules)
    : IRequestHandler<WithdrawSupplementReviewCommand>
{
    public async Task Handle(WithdrawSupplementReviewCommand request, CancellationToken cancellationToken)
    {
        if (!db.Access.CanReadIncidents)
            throw PermissionRefusal.For(modules, db.Access.AgencyId, Permissions.IncidentRead);

        var (incident, link) = await SupplementReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, request.NarrativeId, cancellationToken);
        await SupplementReviewSupport.EnsureReviewableAsync(db, incident, link, cancellationToken);
        link.WithdrawSupplementReview(request.ReviewId, modificationContext.UserId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- Approve ----

/// <summary>
/// Approves a supplement's pending submission <paramref name="ReviewId"/> (1.1 PR 6), after which it is fixed. Refused
/// for its authors unless the agency allows self-approval, outside the reviewer's scope, and for a stale submission.
/// </summary>
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ApproveSupplementCommand(
    Guid IncidentId, Guid NarrativeId, Guid ReviewId, [property: AuditRedact(AuditMask.FreeText)] string? Note = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class ApproveSupplementValidator : AbstractValidator<ApproveSupplementCommand>
{
    public ApproveSupplementValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.NarrativeId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Note)
            .Must(n => n is null || n.Trim().Length <= ReportReviewRules.MaxCommentsLength)
            .WithMessage($"A note can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ApproveSupplementHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, IReportReviewerScope reviewerScope)
    : IRequestHandler<ApproveSupplementCommand>
{
    public async Task Handle(ApproveSupplementCommand request, CancellationToken cancellationToken)
    {
        var (incident, link) = await SupplementReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, request.NarrativeId, cancellationToken);
        await SupplementReviewSupport.EnsureReviewableAsync(db, incident, link, cancellationToken);

        var me = modificationContext.UserId;
        if (!await reviewerScope.MayReviewAsync(me, incident.AgencyId, link.SupplementAuthorsOf(), link.LinkedAtUtc, cancellationToken))
            throw new DomainException("supplement.review.out-of-scope", "You can't review supplements for this author.");

        link.ApproveSupplement(request.ReviewId, me, await SupplementReviewSupport.AllowsSelfApprovalAsync(db, incident.AgencyId, cancellationToken), request.Note);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- Return ----

/// <summary>Returns a supplement's pending submission to its authors with what they must fix (1.1 PR 6).</summary>
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ReturnSupplementCommand(
    Guid IncidentId, Guid NarrativeId, Guid ReviewId, [property: AuditRedact(AuditMask.FreeText)] string Comments) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class ReturnSupplementValidator : AbstractValidator<ReturnSupplementCommand>
{
    public ReturnSupplementValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.NarrativeId).NotEmpty();
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.Comments)
            .Must(c => !string.IsNullOrWhiteSpace(c)).WithMessage("Say what the author must fix before the supplement can be approved.")
            .Must(c => c is null || c.Trim().Length <= ReportReviewRules.MaxCommentsLength)
            .WithMessage($"Comments can't be longer than {ReportReviewRules.MaxCommentsLength} characters.");
    }
}

public sealed class ReturnSupplementHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, IReportReviewerScope reviewerScope)
    : IRequestHandler<ReturnSupplementCommand>
{
    public async Task Handle(ReturnSupplementCommand request, CancellationToken cancellationToken)
    {
        var (incident, link) = await SupplementReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, request.NarrativeId, cancellationToken);
        await SupplementReviewSupport.EnsureReviewableAsync(db, incident, link, cancellationToken);

        var me = modificationContext.UserId;
        if (!await reviewerScope.MayReviewAsync(me, incident.AgencyId, link.SupplementAuthorsOf(), link.LinkedAtUtc, cancellationToken))
            throw new DomainException("supplement.review.out-of-scope", "You can't review supplements for this author.");

        link.ReturnSupplement(request.ReviewId, me, request.Comments);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- The review read ----

/// <summary>A supplement's review: its state, history and what the current user may do (1.1 PR 6).</summary>
public sealed record SupplementReviewDto(
    Guid IncidentId,
    Guid NarrativeId,
    string ReviewStatus,
    string ReviewStatusLabel,
    DateTime? ApprovedAtUtc,
    Guid? ApprovedByUserId,
    string? ApprovedByName,
    bool ApprovalWasSelf,
    Guid? PendingReviewId,
    IReadOnlyList<SupplementReviewEntryDto> History,
    SupplementReviewActionsDto Actions);

public sealed record SupplementReviewEntryDto(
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
    string? Comments,
    bool CommentsHidden);

public sealed record SupplementReviewActionsDto(
    bool CanSubmit, string? CannotSubmitReason,
    bool CanWithdraw,
    bool CanApprove, string? CannotApproveReason,
    bool CanReturn, string? CannotReturnReason,
    bool IsAuthor);

[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetSupplementReviewQuery(Guid IncidentId, Guid NarrativeId) : IRequest<SupplementReviewDto>;

public sealed class GetSupplementReviewValidator : AbstractValidator<GetSupplementReviewQuery>
{
    public GetSupplementReviewValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.NarrativeId).NotEmpty();
    }
}

public sealed class GetSupplementReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext,
    IUserLookupService users,
    IReportReviewerScope reviewerScope)
    : IRequestHandler<GetSupplementReviewQuery, SupplementReviewDto>
{
    public async Task<SupplementReviewDto> Handle(GetSupplementReviewQuery request, CancellationToken cancellationToken)
    {
        var (incident, link) = await SupplementReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, request.NarrativeId, cancellationToken);
        var me = modificationContext.UserId;
        var writers = link.SupplementWritersOf();
        var authors = link.SupplementAuthorsOf();
        var isAuthor = authors.Contains(me);
        var canApprove = currentUser.HasPermission(Permissions.IncidentApprove);
        var allowsSelf = await SupplementReviewSupport.AllowsSelfApprovalAsync(db, incident.AgencyId, cancellationToken);
        // Comments are for the people who must act on them: its authors, anyone who submitted one of its rounds, and reviewers.
        var mayReadComments = isAuthor || canApprove || link.SupplementReviews.Any(r => r.SubmittedByUserId == me);
        // Victim pseudonyms (roadmap 1.27): a comment naming one is shown with the name replaced to a caller who may not see it.
        var screen = (await Release.Pseudonyms.ScreenPseudonyms.LoadAsync(db, currentUser, [incident.Id], cancellationToken)).For(incident.Id);

        var narrativeDeleted = await db.Narratives.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.Id == link.NarrativeId).Select(n => n.IsDeleted).FirstOrDefaultAsync(cancellationToken);
        var incidentLive = !incident.IsDeleted && incident.Status is not (RecordStatus.Voided or RecordStatus.Archived);
        var live = incidentLive && !narrativeDeleted;
        var pending = link.PendingSupplementReview;

        // As the submit and withdraw commands check it: records.write at a scope covering the report (roadmap 1.3, PR 5).
        var writes = await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.RecordsWrite, RecordTarget.Incident(incident.Id), cancellationToken);
        // As the submit command checks it: case.supervise at a scope covering the report (roadmap 1.3, PR 5).
        var supervises = !writers.Contains(me)
                         && await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Incident(incident.Id), cancellationToken);
        string? cannotSubmit =
            narrativeDeleted ? "This supplement has been deleted."
            : !incidentLive ? "Supplements on this report aren't reviewed."
            : link.ReviewStatus is not (ReviewStatuses.NotSubmitted or ReviewStatuses.Returned) ? ReviewStatuses.Label(link.ReviewStatus)
            : !writes ? "You can't write supplements."
            : !writers.Contains(me) && !supervises
                ? "Only the supplement's author, someone who changed it, or a supervisor can submit it."
            : null;

        var inScope = pending is not null && canApprove &&
                      await reviewerScope.MayReviewAsync(me, incident.AgencyId, authors, link.LinkedAtUtc, cancellationToken) &&
                      // As the approve and return commands check: incident.approve at a scope covering the report (1.3 PR 5).
                      await RecordScopeCheck.CoversAsync(db, Permissions.IncidentApprove, RecordTarget.Incident(incident.Id), cancellationToken);
        string? cannotDecide =
            pending is null ? "This supplement isn't waiting for review."
            : !canApprove ? "You can't review supplements."
            : narrativeDeleted ? "This supplement has been deleted."
            : !incidentLive ? "Supplements on this report aren't reviewed."
            : !inScope ? "You can't review supplements for this author."
            : null;
        string? cannotApprove = cannotDecide
            ?? (isAuthor && !allowsSelf ? "You wrote or changed this supplement, so someone else must approve it."
                : isAuthor && !writers.Contains(me) ? "You submitted a supplement you didn't write, so someone else must approve it."
                : null);
        string? cannotReturn = cannotDecide ?? (isAuthor ? "You wrote or changed this supplement. Withdraw it instead." : null);

        var actions = new SupplementReviewActionsDto(
            CanSubmit: cannotSubmit is null, CannotSubmitReason: cannotSubmit,
            CanWithdraw: pending is not null && live && writes &&
                         (me == link.LinkedByUserId || me == pending.SubmittedByUserId),
            CanApprove: cannotApprove is null, CannotApproveReason: cannotApprove,
            CanReturn: cannotReturn is null, CannotReturnReason: cannotReturn,
            IsAuthor: isAuthor);

        var userIds = link.SupplementReviews.Select(r => r.SubmittedByUserId)
            .Concat(link.SupplementReviews.Where(r => r.DecidedByUserId.HasValue).Select(r => r.DecidedByUserId!.Value))
            .Concat(link.ApprovedByUserId is { } a ? [a] : [])
            .Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(userIds, incident.JurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        var history = link.SupplementReviews
            .OrderByDescending(r => r.SubmittedAtUtc)
            .Select(r => new SupplementReviewEntryDto(
                r.Id, r.SubmittedByUserId, NameOf(r.SubmittedByUserId), r.SubmittedAtUtc,
                r.Outcome, ReviewOutcomes.Label(r.Outcome),
                r.DecidedByUserId, NameOf(r.DecidedByUserId), r.DecidedAtUtc, r.IsSelfApproval,
                mayReadComments ? screen.Text(r.Comments) : null,
                CommentsHidden: !mayReadComments && r.Comments is not null))
            .ToList();

        return new SupplementReviewDto(
            incident.Id, link.NarrativeId, link.ReviewStatus, ReviewStatuses.Label(link.ReviewStatus),
            link.ApprovedAtUtc, link.ApprovedByUserId, NameOf(link.ApprovedByUserId), link.ApprovalWasSelf,
            pending?.Id, history, actions);
    }
}

// ---- The queue ----

/// <summary>One supplement waiting for review (1.1 PR 6).</summary>
public sealed record SupplementQueueItemDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    Guid NarrativeId,
    string Title,
    Guid ReviewId,
    Guid SubmittedByUserId,
    string? SubmittedByName,
    DateTime SubmittedAtUtc,
    Guid WrittenByUserId,
    string? WrittenByName) : IAuditSubject
{
    /// <summary>The report, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}

/// <summary>
/// Supplements waiting for review that the current user may decide, in their agency, oldest first: not one they wrote
/// or changed (unless the agency allows self-approval), and not on a deleted, voided or archived report.
/// </summary>
[ScopeCheckedInHandler("Lists only the reports the approver's incident.approve scope covers.")]
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.List)]
public sealed record GetSupplementsAwaitingReviewQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<SupplementQueueItemDto>>;

public sealed class GetSupplementsAwaitingReviewValidator : AbstractValidator<GetSupplementsAwaitingReviewQuery>
{
    public GetSupplementsAwaitingReviewValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetSupplementsAwaitingReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    IUserLookupService users,
    IReportReviewerScope reviewerScope,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetSupplementsAwaitingReviewQuery, PagedResult<SupplementQueueItemDto>>
{
    public async Task<PagedResult<SupplementQueueItemDto>> Handle(GetSupplementsAwaitingReviewQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        var allowsSelf = await SupplementReviewSupport.AllowsSelfApprovalAsync(db, agencyId, cancellationToken);

        // The agency's reports the user may see (the tenant, agency and soft-delete filters, and WhereVisibleTo), as the
        // report queue reads them; their pending supplements, read from the links (the aggregate, never a read model).
        // Only the reports the approver's incident.approve reaches (roadmap 1.3, PR 5).
        var incidents = await db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.IncidentApprove), i => i.Id, i => i.OwningUnitId)
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId &&
                        i.Status != RecordStatus.Voided && i.Status != RecordStatus.Archived)
            .Where(i => db.NarrativeLinks.Any(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == i.Id &&
                                                   l.IsSupplement && l.ReviewStatus == ReviewStatuses.Pending))
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
            .ToListAsync(cancellationToken);
        if (incidents.Count == 0)
            return new PagedResult<SupplementQueueItemDto>([], 0, 1, request.PageSize);

        var incidentsById = incidents.ToDictionary(i => i.Id);
        var incidentIds = incidents.Select(i => i.Id).ToList();

        var links = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && incidentIds.Contains(l.OwnerId) &&
                        l.IsSupplement && l.ReviewStatus == ReviewStatuses.Pending)
            .ToListAsync(cancellationToken);
        var narrativeIds = links.Select(l => l.NarrativeId).ToList();
        var titles = await db.Narratives.AsNoTracking()
            .Where(n => narrativeIds.Contains(n.Id))
            .Select(n => new { n.Id, n.Title })
            .ToDictionaryAsync(n => n.Id, n => n.Title, cancellationToken);

        var rows = new List<(Guid IncidentId, long RecordNumber, string IncidentNum, NarrativeLink Link, SupplementReview Review)>();
        foreach (var link in links)
        {
            if (link.PendingSupplementReview is not { } review || !titles.ContainsKey(link.NarrativeId))
                continue;
            var authors = link.SupplementAuthorsOf();
            var isAuthor = authors.Contains(me);
            // Under self-approval a writer may decide their own supplement; someone who only submitted it may not.
            if (isAuthor && (!allowsSelf || !link.SupplementWritersOf().Contains(me)))
                continue;
            var incident = incidentsById[link.OwnerId];
            if (!await reviewerScope.MayReviewAsync(me, agencyId, authors, link.LinkedAtUtc, cancellationToken))
                continue;
            rows.Add((incident.Id, incident.RecordNumber, incident.IncidentNum, link, review));
        }

        var ordered = rows.OrderBy(r => r.Review.SubmittedAtUtc).ThenBy(r => r.RecordNumber).ToList();
        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var items = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var ids = items.SelectMany(x => new[] { x.Review.SubmittedByUserId, x.Link.LinkedByUserId }).Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(ids, jurisdictionId, cancellationToken);
        string? NameOf(Guid id) => names.TryGetValue(id, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): a title naming one, replaced for a reviewer who may not see the name.
        var shownTitles = await Release.Pseudonyms.ScreenPseudonyms.TitlesAsync(
            db, currentUser, items.Select(x => x.Link.NarrativeId).Distinct().ToDictionary(id => id, id => titles[id]), cancellationToken);
        var dtos = items.Select(x => new SupplementQueueItemDto(
            x.IncidentId, x.RecordNumber, x.IncidentNum, x.Link.NarrativeId, shownTitles[x.Link.NarrativeId], x.Review.Id,
            x.Review.SubmittedByUserId, NameOf(x.Review.SubmittedByUserId), x.Review.SubmittedAtUtc,
            x.Link.LinkedByUserId, NameOf(x.Link.LinkedByUserId))).ToList();

        return new PagedResult<SupplementQueueItemDto>(dtos, total, page, request.PageSize);
    }
}
