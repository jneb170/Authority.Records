using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Queries.GetMyRecentWork;

/// <summary>
/// Reads <see cref="GetMyRecentWorkQuery"/> from the record read models (the returned reports from the incidents, as the
/// "returned to me" queue does), each through <c>WhereVisibleTo</c>, so a type the user cannot read, a switched-off
/// module and a restricted record the user may not see are left out exactly as on the lists.
/// </summary>
/// <remarks>
/// "Created or changed" is what the record's own stamps can say: the user created it, or made its last change. A record
/// the user changed before a colleague's later change is listed only if the user created it, and then with the time
/// they created it, so neither the row nor its order says anything about the colleague.
/// </remarks>
public sealed class GetMyRecentWorkHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<GetMyRecentWorkQuery, MyRecentWorkDto>
{
    private const int Rows = GetMyRecentWorkQuery.RowsPerSection;
    private const string Draft = nameof(RecordStatus.Draft);

    public async Task<MyRecentWorkDto> Handle(GetMyRecentWorkQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        // No user, no work: never anyone else's.
        if (me == Guid.Empty)
            return new MyRecentWorkDto([], 0, []);

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        // One snapshot of what the user may see, for every read below. EF Core contexts are not thread-safe, so the
        // reads run one after another.
        var access = db.Access;

        var returned = access.CanReadIncidents
            ? await ReturnedReports.ToUserAsync(db, access, jurisdictionId, agencyId, me, cancellationToken)
            : [];
        var returnedIds = returned.Select(x => x.Incident.Id).ToList();

        var incidents = db.IncidentReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted);
        var arrests = db.ArrestReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(r => r.JurisdictionId == jurisdictionId);
        var citations = db.CitationReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(r => r.JurisdictionId == jurisdictionId);

        // Drafts: the reports returned to the user, then what they started that is still a draft.
        var returnedRows = returnedIds.Count == 0
            ? []
            : await incidents.Where(r => returnedIds.Contains(r.Id)).ToListAsync(cancellationToken);

        var incidentDrafts = incidents.Where(r => r.CreatedBy == me && r.Status == Draft && !returnedIds.Contains(r.Id));
        var arrestDrafts = arrests.Where(r => r.CreatedBy == me && r.Status == Draft);
        var citationDrafts = citations.Where(r => r.CreatedBy == me && !r.IsIssued);

        var draftCount = returnedRows.Count
            + await incidentDrafts.CountAsync(cancellationToken)
            + await arrestDrafts.CountAsync(cancellationToken)
            + await citationDrafts.CountAsync(cancellationToken);

        var startedDrafts = new List<MyWorkItemDto>();
        startedDrafts.AddRange((await incidentDrafts
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Incident(r, me)));
        startedDrafts.AddRange((await arrestDrafts
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Arrest(r, me)));
        startedDrafts.AddRange((await citationDrafts
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Citation(r, me)));

        var returnedById = returned.ToDictionary(x => x.Incident.Id, x => x.Review);
        var drafts = returnedRows
            .Select(r => (Row: r, Review: returnedById[r.Id]))
            .OrderByDescending(x => x.Review.DecidedAtUtc ?? x.Review.SubmittedAtUtc).ThenByDescending(x => x.Row.RecordNumber)
            .Select(x => ReturnedIncident(x.Row, x.Review, me))
            .Concat(Newest(startedDrafts))
            .Take(Rows)
            .ToList();

        // Recent: every other record the user created or made the last change to. A record in the drafts section's
        // reach (a draft the user started, a report returned to them) is left out, so no record is in both.
        var recent = new List<MyWorkItemDto>();
        recent.AddRange((await incidents
                .Where(r => (r.CreatedBy == me || r.ModifiedBy == me)
                            && !(r.CreatedBy == me && r.Status == Draft)
                            && !returnedIds.Contains(r.Id))
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Incident(r, me)));
        recent.AddRange((await arrests
                .Where(r => (r.CreatedBy == me || r.ModifiedBy == me) && !(r.CreatedBy == me && r.Status == Draft))
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Arrest(r, me)));
        recent.AddRange((await citations
                .Where(r => (r.CreatedBy == me || r.ModifiedBy == me) && !(r.CreatedBy == me && !r.IsIssued))
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Citation(r, me)));
        // Names are the jurisdiction's shared index; a name merged into another is no longer a record of its own.
        recent.AddRange((await db.NameReadModels.AsNoTracking()
                .WhereVisibleTo(access)
                .Where(r => r.JurisdictionId == jurisdictionId && r.MergedIntoNameId == null && (r.CreatedBy == me || r.ModifiedBy == me))
                .OrderByDescending(r => r.ModifiedBy == me ? r.UpdatedAtUtc : r.CreatedAtUtc).ThenByDescending(r => r.RecordNumber)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(r => Name(r, me)));

        return new MyRecentWorkDto(drafts, draftCount, Newest(recent).Take(Rows).ToList());
    }

    private static IEnumerable<MyWorkItemDto> Newest(IEnumerable<MyWorkItemDto> items) =>
        items.OrderByDescending(i => i.ActivityAtUtc).ThenBy(i => i.RecordType, StringComparer.Ordinal).ThenByDescending(i => i.RecordNumber);

    /// <summary>
    /// What the user last did to a record, by its stamps: its last change when they made it (a save within a minute of
    /// their own create is still the create, as the create pages save straight after creating), else its creation.
    /// Only called for a record the user created or last changed.
    /// </summary>
    internal static (string Activity, DateTime AtUtc) LastActivity(Guid me, Guid createdBy, Guid? modifiedBy, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        if (modifiedBy == me)
            return (createdBy == me && updatedAtUtc <= createdAtUtc.AddMinutes(1) ? "Created" : "Changed", updatedAtUtc);
        return ("Created", createdAtUtc);
    }

    private static MyWorkItemDto Incident(ReadModels.IncidentReadModel r, Guid me)
    {
        var (activity, at) = LastActivity(me, r.CreatedBy, r.ModifiedBy, r.CreatedAtUtc, r.UpdatedAtUtc);
        // A returned report waits on someone only while it can still be resubmitted (a draft or open report, as
        // ReturnedReports reads it); one closed after approval was turned off keeps the status but waits on no one.
        var waiting = r.ReviewStatus == ReviewStatuses.Pending
            || (r.ReviewStatus == ReviewStatuses.Returned
                && r.Status is nameof(RecordStatus.Draft) or nameof(RecordStatus.Open));
        return new MyWorkItemDto(
            "Incident", r.Id, r.RecordNumber, NumberOr(r.IncidentNum, r.RecordNumber), r.Description, r.Status,
            waiting ? r.ReviewStatus : null, activity, at);
    }

    /// <summary>
    /// A report returned to the user. They created it or last changed it, or made the returned submission; the row shows
    /// the latest of those, so a report they only submitted shows its submission.
    /// </summary>
    private static MyWorkItemDto ReturnedIncident(ReadModels.IncidentReadModel r, Domain.Entities.IncidentReview review, Guid me)
    {
        var item = Incident(r, me) with { Review = ReviewStatuses.Returned };
        var touched = r.CreatedBy == me || r.ModifiedBy == me;
        if (review.SubmittedByUserId == me && (!touched || review.SubmittedAtUtc > item.ActivityAtUtc))
            return item with { Activity = "Submitted", ActivityAtUtc = review.SubmittedAtUtc };
        return item;
    }

    private static MyWorkItemDto Arrest(ReadModels.ArrestReadModel r, Guid me)
    {
        var (activity, at) = LastActivity(me, r.CreatedBy, r.ModifiedBy, r.CreatedAtUtc, r.UpdatedAtUtc);
        return new MyWorkItemDto("Arrest", r.Id, r.RecordNumber, NumberOr(r.ArrestNum, r.RecordNumber), null, r.Status, null, activity, at);
    }

    private static MyWorkItemDto Citation(ReadModels.CitationReadModel r, Guid me)
    {
        var (activity, at) = LastActivity(me, r.CreatedBy, r.ModifiedBy, r.CreatedAtUtc, r.UpdatedAtUtc);
        return new MyWorkItemDto(
            "Citation", r.Id, r.RecordNumber, NumberOr(r.CitationNum, r.RecordNumber), r.Description, r.IsIssued ? "Issued" : "Pending", null,
            activity, at);
    }

    private static MyWorkItemDto Name(ReadModels.NameReadModel r, Guid me)
    {
        var (activity, at) = LastActivity(me, r.CreatedBy, r.ModifiedBy, r.CreatedAtUtc, r.UpdatedAtUtc);
        return new MyWorkItemDto("Name", r.Id, r.RecordNumber, NameIdentifier(r), null, null, null, activity, at);
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    /// <summary>"Last, First" for a person, the business name for a business, as the classic recent activity names them.</summary>
    private static string NameIdentifier(ReadModels.NameReadModel r)
    {
        var last = r.LastOrBusinessName.Trim();
        if (string.IsNullOrWhiteSpace(last))
            return $"#{r.RecordNumber}";
        if (r.NameType.Equals("Business", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(r.FirstName))
            return last;
        return $"{last}, {r.FirstName.Trim()}";
    }
}
