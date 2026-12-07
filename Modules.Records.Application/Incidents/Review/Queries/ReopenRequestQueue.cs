using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Review.Queries;

/// <summary>A closed incident report someone asked to have reopened (roadmap 1.1 PR 8), in the deciders' queue.</summary>
public sealed record ReopenRequestQueueItemDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    string Description,
    DateTime? OccurredOn,
    Guid RequestId,
    Guid RequestedByUserId,
    string? RequestedByName,
    DateTime RequestedAtUtc,
    string Reason) : IAuditSubject
{
    /// <summary>The report, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}

/// <summary>
/// Requests to reopen a closed incident report that the current user may decide (1.1 PR 8): in their agency, on reports
/// they can read, not their own requests, oldest first.
/// </summary>
[ScopeCheckedInHandler("Lists only the reports the decider's incident.reopen scope covers.")]
[RequiresPermission(Permissions.IncidentReopen)]
[Audited(AuditKind.List)]
public sealed record GetReopenRequestsAwaitingDecisionQuery(int PageNumber = 1, int PageSize = 25) : IRequest<PagedResult<ReopenRequestQueueItemDto>>;

public sealed class GetReopenRequestsAwaitingDecisionValidator : AbstractValidator<GetReopenRequestsAwaitingDecisionQuery>
{
    public GetReopenRequestsAwaitingDecisionValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetReopenRequestsAwaitingDecisionHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    Domain.Abstractions.IModificationContext modificationContext,
    IUserLookupService users,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetReopenRequestsAwaitingDecisionQuery, PagedResult<ReopenRequestQueueItemDto>>
{
    public async Task<PagedResult<ReopenRequestQueueItemDto>> Handle(GetReopenRequestsAwaitingDecisionQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();

        // The tenant, agency and soft-delete query filters apply; WhereVisibleTo leaves the queue empty for a user who can't
        // read incidents, and keeps out a report a record restriction hides from them; the agency is also named, so a
        // jurisdiction-wide user never sees another agency's queue. Only closed reports: a request on any other is not
        // one an approval can carry out.
        // Only the reports the decider's incident.reopen reaches (roadmap 1.3, PR 5).
        var candidates = await db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .WhereInScope(db.Access, db.Access.ScopeFor(Permissions.IncidentReopen), i => i.Id, i => i.OwningUnitId)
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && i.Status == RecordStatus.Closed)
            .Where(i => i.ReopenRequests.Any(r => r.Outcome == ReopenRequestOutcomes.Pending && r.RequestedByUserId != me))
            .ToListAsync(cancellationToken);

        // The pending request is a row of the incident's owned history, which EF can't page over in SQL; the queue holds
        // the requests waiting right now, a short list, so the rest is done in memory, as the review queues do.
        var ordered = candidates
            .Select(i => (Incident: i, Request: i.PendingReopenRequest))
            .Where(x => x.Request is not null && x.Request.RequestedByUserId != me)
            .OrderBy(x => x.Request!.RequestedAtUtc).ThenBy(x => x.Incident.RecordNumber)
            .ToList();

        // As ListPaging: a page past the last reads the last page.
        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var items = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var ids = items.Select(x => x.Request!.RequestedByUserId).Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(ids, jurisdictionId, cancellationToken);

        // Victim pseudonyms (roadmap 1.27): the description and the reason as the caller may see them.
        var screens = await Release.Pseudonyms.ScreenPseudonyms.LoadAsync(db, currentUser, items.Select(x => (Guid?)x.Incident.Id), cancellationToken);
        var dtos = items.Select(x =>
        {
            var screen = screens.For(x.Incident.Id);
            return new ReopenRequestQueueItemDto(
                x.Incident.Id, x.Incident.RecordNumber, x.Incident.IncidentNum, screen.Text(x.Incident.Description) ?? x.Incident.Description,
                x.Incident.OccurredOn, x.Request!.Id, x.Request.RequestedByUserId, names.GetValueOrDefault(x.Request.RequestedByUserId),
                x.Request.RequestedAtUtc, screen.Text(x.Request.Reason) ?? x.Request.Reason);
        }).ToList();

        return new PagedResult<ReopenRequestQueueItemDto>(dtos, total, page, request.PageSize);
    }
}
