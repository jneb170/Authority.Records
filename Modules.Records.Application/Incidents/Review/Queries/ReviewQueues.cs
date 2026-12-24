using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Review.Queries;

/// <summary>One report in a review queue (roadmap 1.1).</summary>
public sealed record ReviewQueueItemDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    string Description,
    DateTime? OccurredOn,
    string RecordStatus,
    Guid ReviewId,
    Guid CreatedByUserId,
    string? CreatedByName,
    Guid SubmittedByUserId,
    string? SubmittedByName,
    DateTime SubmittedAtUtc,
    int NibrsErrorCount,
    int NibrsWarningCount,
    Guid? ReturnedByUserId,
    string? ReturnedByName,
    DateTime? ReturnedAtUtc,
    string? ReturnComments) : IAuditSubject
{
    /// <summary>The report, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}

/// <summary>
/// Incident reports waiting for review that the current user may decide, in their agency, oldest first: not
/// one they wrote or changed (unless the agency allows self-approval), and not deleted or voided.
/// </summary>
[ScopeCheckedInHandler("Lists only the reports the approver's incident.approve scope covers.")]
[RequiresPermission(Permissions.IncidentApprove)]
[Audited(AuditKind.List)]
public sealed record GetReportsAwaitingReviewQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<ReviewQueueItemDto>>;

/// <summary>Incident reports returned to the current user (as creator, last submitter or reporting officer), in their agency, newest return first.</summary>
[ScopeCheckedInHandler("Lists only the reports the user's incident.write scope covers.")]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.List)]
public sealed record GetReportsReturnedToMeQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<ReviewQueueItemDto>>;

public sealed class GetReportsAwaitingReviewValidator : AbstractValidator<GetReportsAwaitingReviewQuery>
{
    public GetReportsAwaitingReviewValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetReportsReturnedToMeValidator : AbstractValidator<GetReportsReturnedToMeQuery>
{
    public GetReportsReturnedToMeValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

internal sealed record ReviewQueueRow(
    Guid IncidentId, long RecordNumber, string IncidentNum, string Description, DateTime? OccurredOn, RecordStatus Status,
    Guid CreatedBy, Guid ReviewId, Guid SubmittedBy, DateTime SubmittedAt, int Errors, int Warnings,
    Guid? DecidedBy, DateTime? DecidedAt, string? Comments)
{
    public static ReviewQueueRow From(Domain.Entities.Incident i, Domain.Entities.IncidentReview r, string? comments) => new(
        i.Id, i.RecordNumber, i.IncidentNum, i.Description, i.OccurredOn, i.Status, i.CreatedBy,
        r.Id, r.SubmittedByUserId, r.SubmittedAtUtc, r.NibrsErrorCount, r.NibrsWarningCount,
        r.DecidedByUserId, r.DecidedAtUtc, comments);
}

public sealed class GetReportsAwaitingReviewHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    Domain.Abstractions.IModificationContext modificationContext,
    IUserLookupService users,
    IReportReviewerScope reviewerScope,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetReportsAwaitingReviewQuery, PagedResult<ReviewQueueItemDto>>
{
    public async Task<PagedResult<ReviewQueueItemDto>> Handle(GetReportsAwaitingReviewQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var agencyId = tenantProvider.GetAgencyId();
        var policy = await IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, cancellationToken);

        // The tenant, agency and soft-delete query filters apply, and WhereVisibleTo leaves the queue empty for a
        // user who can't read incidents (the module off, or incident.read taken from their role); the agency is also
        // named, so a jurisdiction-wide user never sees another agency's queue.
        var pending = db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(i => i.JurisdictionId == tenantProvider.GetJurisdictionId() && i.AgencyId == agencyId)
            .Where(i => i.ReviewStatus == ReviewStatuses.Pending && i.Status != RecordStatus.Voided && i.Status != RecordStatus.Archived);

        if (!policy.AllowsSelfApproval)
        {
            // The report's authors may not decide it (IncidentReviewSupport.GetContributorsAsync): its creator, who changed
            // it since its last approval (or ever, who had it started for them, D17), and its reporting officer (post-MVP
            // item 1) whatever they changed.
            pending = pending.Where(i =>
                i.CreatedBy != me &&
                !db.IncidentContributors.Any(c => c.IncidentId == i.Id && c.UserId == me &&
                                                  (i.ApprovedAtUtc == null || c.LastChangedAtUtc > i.ApprovedAtUtc ||
                                                   (i.CreatedBy == Guid.Empty && db.InterfaceRecordSources.Any(s =>
                                                       s.RecordId == i.Id && s.MadeRecord && s.DraftedForUserId == me)))) &&
                !db.OfficersOfRecord.Any(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == i.Id &&
                                              o.Role == Domain.Entities.OfficerOfRecordRoles.Reporting && o.UserId == me));
        }

        // Only the reports the approver's incident.approve reaches (roadmap 1.3, PR 5): the queue offers nothing the
        // approve command would refuse.
        pending = pending.WhereInScope(db.Access, db.Access.ScopeFor(Permissions.IncidentApprove), i => i.Id, i => i.OwningUnitId);
        pending = reviewerScope.FilterReviewable(pending, me, agencyId);

        // The pending submission is a row of the incident's owned history, which EF can't page over in SQL. The
        // queue holds the agency's reports waiting right now, a short list, so the rest is done in memory.
        var candidates = await pending.ToListAsync(cancellationToken);

        // Under self-approval a writer may decide their own report, but someone who only submitted another
        // officer's report may not (Incident.ApproveReport), so it isn't theirs to decide.
        var ids = candidates.Select(i => i.Id).ToList();
        var mine = policy.AllowsSelfApproval
            ? (await db.IncidentContributors.AsNoTracking()
                  .Where(c => ids.Contains(c.IncidentId) && c.UserId == me)
                  .Select(c => new { c.IncidentId, c.LastChangedAtUtc })
                  .ToListAsync(cancellationToken))
            : [];
        var reporting = policy.AllowsSelfApproval
            ? (await db.OfficersOfRecord.AsNoTracking()
                  .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && ids.Contains(o.OwnerId) &&
                              o.Role == Domain.Entities.OfficerOfRecordRoles.Reporting && o.UserId == me)
                  .Select(o => o.OwnerId)
                  .ToListAsync(cancellationToken)).ToHashSet()
            : [];
        // Started for them from a dispatch call (D17) and worked on: theirs whatever came after, as a report they created is.
        var startedForMe = policy.AllowsSelfApproval
            ? (await db.InterfaceRecordSources.AsNoTracking()
                  .Where(s => ids.Contains(s.RecordId) && s.MadeRecord && s.DraftedForUserId == me)
                  .Select(s => s.RecordId)
                  .ToListAsync(cancellationToken)).ToHashSet()
            : [];
        bool Wrote(Domain.Entities.Incident i) =>
            i.CreatedBy == me || reporting.Contains(i.Id) ||
            mine.Any(c => c.IncidentId == i.Id && (i.ApprovedAtUtc == null || c.LastChangedAtUtc > i.ApprovedAtUtc || startedForMe.Contains(i.Id)));

        var rows = candidates
            .Select(i => (Incident: i, Review: i.PendingReview))
            .Where(x => x.Review is not null && (x.Review.SubmittedByUserId != me || (policy.AllowsSelfApproval && Wrote(x.Incident))))
            .Select(x => ReviewQueueRow.From(x.Incident, x.Review!, comments: null))
            .OrderBy(x => x.SubmittedAt).ThenBy(x => x.RecordNumber)
            .ToList();

        return await ReviewQueueReader.ReadAsync(db, currentUser, rows, request.PageNumber, request.PageSize, users, tenantProvider.GetJurisdictionId(), cancellationToken);
    }
}

public sealed class GetReportsReturnedToMeHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    Domain.Abstractions.IModificationContext modificationContext,
    IUserLookupService users,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetReportsReturnedToMeQuery, PagedResult<ReviewQueueItemDto>>
{
    public async Task<PagedResult<ReviewQueueItemDto>> Handle(GetReportsReturnedToMeQuery request, CancellationToken cancellationToken)
    {
        // Only the reports the user's incident.write reaches (roadmap 1.3, PR 5): one they could not resubmit is not theirs to fix.
        var returned = await ReturnedReports.ToUserAsync(
            db, db.Access, tenantProvider.GetJurisdictionId(), tenantProvider.GetAgencyId(), modificationContext.UserId, cancellationToken,
            scopedBy: Permissions.IncidentWrite);

        var rows = returned
            .Select(x => ReviewQueueRow.From(x.Incident, x.Review, x.Review.Comments))
            .OrderByDescending(x => x.DecidedAt).ThenBy(x => x.RecordNumber)
            .ToList();

        return await ReviewQueueReader.ReadAsync(db, currentUser, rows, request.PageNumber, request.PageSize, users, tenantProvider.GetJurisdictionId(), cancellationToken);
    }
}

/// <summary>
/// The incident reports returned to a user, as the "returned to me" queue and the home page's recent work
/// (<c>GetMyRecentWorkQuery</c>) both list them: in the agency, visible to the user, returned and still able to be
/// resubmitted, where the user created the report, made the submission that was returned, or is its reporting officer.
/// </summary>
internal static class ReturnedReports
{
    /// <summary>
    /// Each report with its returned submission, in no particular order; with <paramref name="scopedBy"/>, only those the
    /// user's scope for that permission covers (roadmap 1.3, PR 5).
    /// </summary>
    public static async Task<List<(Domain.Entities.Incident Incident, Domain.Entities.IncidentReview Review)>> ToUserAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken,
        string? scopedBy = null)
    {
        // The reports the user is the reporting officer of (post-MVP item 1), who answers for the report as its writer does.
        var reporting = db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.Role == Domain.Entities.OfficerOfRecordRoles.Reporting && o.UserId == userId)
            .Select(o => o.OwnerId);
        var incidents = db.Incidents.AsNoTracking().WhereVisibleTo(access);
        if (scopedBy is not null)
            incidents = incidents.WhereInScope(access, access.ScopeFor(scopedBy), i => i.Id, i => i.OwningUnitId);
        var returned = await incidents
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId)
            // Only reports that can still be resubmitted: one closed after approval was turned off cannot be.
            .Where(i => i.ReviewStatus == ReviewStatuses.Returned && (i.Status == RecordStatus.Draft || i.Status == RecordStatus.Open))
            // Narrows what is read to the user's reports; the check below decides.
            .Where(i => i.CreatedBy == userId || i.Reviews.Any(r => r.SubmittedByUserId == userId) || reporting.Contains(i.Id))
            .ToListAsync(cancellationToken);
        var returnedIds = returned.Select(i => i.Id).ToList();
        var reportingIds = (await reporting.Where(id => returnedIds.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();

        // The latest submission of a returned report is the returned one.
        return returned
            .Select(i => (Incident: i, Review: i.Reviews.Where(r => r.Outcome == ReviewOutcomes.Returned).MaxBy(r => r.SubmittedAtUtc)))
            .Where(x => x.Review is not null
                        && (x.Incident.CreatedBy == userId || x.Review.SubmittedByUserId == userId || reportingIds.Contains(x.Incident.Id)))
            .Select(x => (x.Incident, x.Review!))
            .ToList();
    }
}

internal static class ReviewQueueReader
{
    public static async Task<PagedResult<ReviewQueueItemDto>> ReadAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser,
        IReadOnlyList<ReviewQueueRow> ordered, int pageNumber, int pageSize, IUserLookupService users, Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        // As ListPaging: a page past the last reads the last page.
        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var ids = items.SelectMany(x => new[] { x.CreatedBy, x.SubmittedBy })
            .Concat(items.Where(x => x.DecidedBy.HasValue).Select(x => x.DecidedBy!.Value))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(ids, jurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): the description and the reviewer's comments as the caller may see them.
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, items.Select(x => (Guid?)x.IncidentId), cancellationToken);
        var dtos = items.Select(x =>
        {
            var screen = screens.For(x.IncidentId);
            return new ReviewQueueItemDto(
                x.IncidentId, x.RecordNumber, x.IncidentNum, screen.Text(x.Description) ?? x.Description, x.OccurredOn, x.Status.ToString(),
                x.ReviewId, x.CreatedBy, NameOf(x.CreatedBy), x.SubmittedBy, NameOf(x.SubmittedBy), x.SubmittedAt,
                x.Errors, x.Warnings,
                x.Comments is null ? null : x.DecidedBy, x.Comments is null ? null : NameOf(x.DecidedBy),
                x.Comments is null ? null : x.DecidedAt, screen.Text(x.Comments));
        }).ToList();

        return new PagedResult<ReviewQueueItemDto>(dtos, total, page, pageSize);
    }
}
