using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Review.Supplements;

// The supplements a user still owes (post-MVP item 3, PR 2; Documents/specs/supplements-from-the-incident.md): written while
// the agency reviews supplements and not yet submitted, or returned with what to fix. Supplements are everyone's now (PR 1),
// so the officer who wrote one on a closed report from the incident needs a way back to it; the home page lists them.

/// <summary>One supplement the current user still owes: not submitted, or returned to them.</summary>
/// <param name="ReviewStatus">One of <see cref="ReviewStatuses"/>: <c>NotSubmitted</c> or <c>Returned</c>.</param>
/// <param name="SinceUtc">When it began to wait on the user: when it was written, or when it was returned.</param>
/// <param name="ReturnComments">What the reviewer asked to be fixed, for a returned supplement.</param>
public sealed record SupplementToFinishDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    Guid NarrativeId,
    string Title,
    string ReviewStatus,
    string ReviewStatusLabel,
    DateTime WrittenAtUtc,
    DateTime SinceUtc,
    string? ReturnedByName,
    string? ReturnComments) : IAuditSubject
{
    /// <summary>The report, for the audit row of the list that named it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}

/// <summary>
/// The supplements the current user still owes, in their agency, oldest first: ones they wrote that are not submitted, and
/// ones returned to them (as their writer, or as the submitter of the round that was returned), with the comments. Only on
/// reports they can see and that their <c>records.write</c> reaches, as submitting asks, and never on a deleted, voided or
/// archived report, where supplements are not reviewed.
/// </summary>
[ScopeCheckedInHandler("Lists only the reports the user's records.write scope covers.")]
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.List)]
public sealed record GetSupplementsToFinishQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<SupplementToFinishDto>>;

public sealed class GetSupplementsToFinishValidator : AbstractValidator<GetSupplementsToFinishQuery>
{
    public GetSupplementsToFinishValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetSupplementsToFinishHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    IUserLookupService users,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetSupplementsToFinishQuery, PagedResult<SupplementToFinishDto>>
{
    public async Task<PagedResult<SupplementToFinishDto>> Handle(GetSupplementsToFinishQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();

        // The supplement links that may be the user's, read from the aggregate (never a read model): written by them, or
        // submitted by them in a round since returned. The check below decides on the latest returned round.
        var links = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId && l.OwnerType == NarrativeOwnerTypes.Incident && l.IsSupplement &&
                        (l.ReviewStatus == ReviewStatuses.NotSubmitted || l.ReviewStatus == ReviewStatuses.Returned))
            .Where(l => l.LinkedByUserId == me || l.SupplementReviews.Any(r => r.SubmittedByUserId == me))
            .ToListAsync(cancellationToken);
        if (links.Count == 0)
            return new PagedResult<SupplementToFinishDto>([], 0, 1, request.PageSize);

        // Their reports as the user may see them (the tenant, agency and soft-delete filters, and WhereVisibleTo), in the
        // agency, still reviewed, and within the user's records.write scope (roadmap 1.3, PR 5): one they could not submit
        // is not theirs to finish.
        var reportIds = links.Select(l => l.OwnerId).Distinct().ToList();
        var incidents = await db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.RecordsWrite), i => i.Id, i => i.OwningUnitId)
            .Where(i => reportIds.Contains(i.Id) && i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId &&
                        i.Status != RecordStatus.Voided && i.Status != RecordStatus.Archived)
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
            .ToDictionaryAsync(i => i.Id, cancellationToken);

        // The supplements themselves, as the soft-delete filter leaves them: a deleted one is owed by nobody.
        var narrativeIds = links.Where(l => incidents.ContainsKey(l.OwnerId)).Select(l => l.NarrativeId).ToList();
        var titles = narrativeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Narratives.AsNoTracking()
                .Where(n => narrativeIds.Contains(n.Id))
                .Select(n => new { n.Id, n.Title })
                .ToDictionaryAsync(n => n.Id, n => n.Title, cancellationToken);

        var rows = new List<(NarrativeLink Link, SupplementReview? Returned, DateTime Since)>();
        foreach (var link in links)
        {
            if (!incidents.ContainsKey(link.OwnerId) || !titles.ContainsKey(link.NarrativeId))
                continue;
            if (link.ReviewStatus == ReviewStatuses.Returned)
            {
                // Returned to its writer and to whoever submitted the round returned, as a report is to its creator and its
                // last submitter. The latest returned round is the one whose comments still need addressing.
                var returned = link.SupplementReviews.Where(r => r.Outcome == ReviewOutcomes.Returned).MaxBy(r => r.SubmittedAtUtc);
                if (link.LinkedByUserId != me && returned?.SubmittedByUserId != me)
                    continue;
                // A submitter who is not one of its writers submitted it as a supervisor: it is theirs to finish only while
                // they still may submit it, with case.supervise at a scope covering the report, as the submit command checks.
                if (link.LinkedByUserId != me && !link.SupplementWritersOf().Contains(me)
                    && !await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Incident(link.OwnerId), cancellationToken))
                    continue;
                rows.Add((link, returned, returned?.DecidedAtUtc ?? link.LinkedAtUtc));
            }
            else if (link.LinkedByUserId == me)
                rows.Add((link, null, link.LinkedAtUtc));
        }

        var ordered = rows
            .OrderBy(r => r.Since)
            .ThenBy(r => incidents[r.Link.OwnerId].RecordNumber)
            .ThenBy(r => r.Link.NarrativeId)
            .ToList();
        // As ListPaging: a page past the last reads the last page.
        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var items = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var deciders = items.Where(x => x.Returned?.DecidedByUserId is not null).Select(x => x.Returned!.DecidedByUserId!.Value).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = deciders.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(deciders, jurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): a title or a reviewer's comment naming one, as the caller may see it.
        var shownTitles = await Release.Pseudonyms.ScreenPseudonyms.TitlesAsync(
            db, currentUser, items.Select(x => x.Link.NarrativeId).Distinct().ToDictionary(id => id, id => titles[id]), cancellationToken);
        var screens = await Release.Pseudonyms.ScreenPseudonyms.LoadAsync(db, currentUser, items.Select(x => (Guid?)x.Link.OwnerId), cancellationToken);

        var dtos = items.Select(x =>
        {
            var incident = incidents[x.Link.OwnerId];
            return new SupplementToFinishDto(
                incident.Id, incident.RecordNumber, incident.IncidentNum, x.Link.NarrativeId, shownTitles[x.Link.NarrativeId],
                x.Link.ReviewStatus, ReviewStatuses.Label(x.Link.ReviewStatus), x.Link.LinkedAtUtc, x.Since,
                NameOf(x.Returned?.DecidedByUserId), screens.For(incident.Id).Text(x.Returned?.Comments));
        }).ToList();

        return new PagedResult<SupplementToFinishDto>(dtos, total, page, request.PageSize);
    }
}
