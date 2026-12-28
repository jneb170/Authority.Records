using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Officers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Queries.GetMyRecentWork;

/// <summary>
/// Reads <see cref="GetMyRecentWorkQuery"/> from the record read models (the returned reports from the incidents, as the
/// "returned to me" queue does), each through <c>WhereVisibleTo</c>, so a type the user cannot read, a switched-off
/// module and a restricted record the user may not see are left out exactly as on the lists.
/// </summary>
/// <remarks>
/// "Created or changed" is the user's own: they created the record (its stamp), or changed it, as the per-user store
/// (<see cref="UserRecordChange"/>) keeps it, whoever changed it since; the record's "modified by" stamp is not read, since
/// it forgets the user's change once a colleague changes the record, and names whoever took a step of a report's review.
/// A row's time and order are the user's last change, else their creation, so neither says anything about a colleague.
/// The store keeps the user's changes in the agency they were working in, from the release that added it: a record the
/// user changed before then, and did not create, is not listed.
/// A draft the interface engine started from a dispatch call (roadmap 1G.0, D17) was created by nobody: it is among the drafts of its
/// reporting officer, whoever that is now, from when it was made.
/// </remarks>
public sealed class GetMyRecentWorkHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetMyRecentWorkQuery, MyRecentWorkDto>
{
    private const int Rows = GetMyRecentWorkQuery.RowsPerSection;
    private const string Draft = nameof(RecordStatus.Draft);
    private const string FromCall = "FromCall";

    public async Task<MyRecentWorkDto> Handle(GetMyRecentWorkQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        // No user, no work: never anyone else's.
        if (me == Guid.Empty)
            return new MyRecentWorkDto([], 0, 0, []);

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        // One snapshot of what the user may see, for every read below. EF Core contexts are not thread-safe, so the
        // reads run one after another.
        var access = db.Access;

        // The user's own changes to records of a type, in the agency they are working in.
        IQueryable<UserRecordChange> MyChanges(string recordType) =>
            db.UserRecordChanges.Where(c => c.UserId == me && c.AgencyId == agencyId && c.RecordType == recordType);
        var myIncidentChanges = MyChanges(UserRecordChangeTypes.Incident);
        var myArrestChanges = MyChanges(UserRecordChangeTypes.Arrest);
        var myCitationChanges = MyChanges(UserRecordChangeTypes.Citation);

        var returned = access.CanReadIncidents
            // As the returned queue lists them: only those the user's incident.write reaches (roadmap 1.3, PR 5).
            ? await ReturnedReports.ToUserAsync(db, access, jurisdictionId, agencyId, me, cancellationToken,
                scopedBy: Permissions.IncidentWrite)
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
            : await WithMyLastChange(incidents.Where(r => returnedIds.Contains(r.Id)), myIncidentChanges).ToListAsync(cancellationToken);

        // A draft the interface engine started for the user (roadmap 1G.0, D17), which nobody created, is theirs to finish.
        var startedForMe = ReportWriters.StartedFor(db, me);
        var incidentDrafts = incidents.Where(r => (r.CreatedBy == me || (r.CreatedBy == Guid.Empty && startedForMe.Contains(r.Id)))
                                                  && r.Status == Draft && !returnedIds.Contains(r.Id));
        var arrestDrafts = arrests.Where(r => r.CreatedBy == me && r.Status == Draft);
        var citationDrafts = citations.Where(r => r.CreatedBy == me && !r.IsIssued);

        var draftCount = returnedRows.Count
            + await incidentDrafts.CountAsync(cancellationToken)
            + await arrestDrafts.CountAsync(cancellationToken)
            + await citationDrafts.CountAsync(cancellationToken);

        // Of those, what the user still has to finish: a report returned to them is in its own queue, and one a reviewer has
        // waits on the reviewer. An arrest's row says where it stands in review too, as an incident's does.
        var arrestReviews = db.Arrests.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(a => a.JurisdictionId == jurisdictionId
                        && (a.ReviewStatus == ReviewStatuses.Pending || a.ReviewStatus == ReviewStatuses.Returned));
        var toFinishCount = await incidentDrafts.CountAsync(r => r.ReviewStatus != ReviewStatuses.Pending, cancellationToken)
            + await arrestDrafts.CountAsync(r => !arrestReviews.Any(a => a.Id == r.Id), cancellationToken)
            + await citationDrafts.CountAsync(cancellationToken);

        var startedDrafts = new List<MyWorkItemDto>();
        startedDrafts.AddRange((await LastWorkedFirst(WithMyLastChange(incidentDrafts, myIncidentChanges))
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Incident(x, me)));
        var arrestRows = await MineLastWorkedFirst(WithMyLastChange(arrestDrafts, myArrestChanges), me)
            .Take(Rows).ToListAsync(cancellationToken);
        var arrestRowIds = arrestRows.Select(x => x.Row.Id).ToList();
        var arrestReviewOf = arrestRowIds.Count == 0
            ? []
            : await arrestReviews.Where(a => arrestRowIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.ReviewStatus, cancellationToken);
        startedDrafts.AddRange(arrestRows.Select(x => Arrest(x, me) with { Review = arrestReviewOf.GetValueOrDefault(x.Row.Id) }));
        startedDrafts.AddRange((await MineLastWorkedFirst(WithMyLastChange(citationDrafts, myCitationChanges), me)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Citation(x, me)));

        var returnedById = returned.ToDictionary(x => x.Incident.Id, x => x.Review);
        var drafts = returnedRows
            .Select(x => (Stamped: x, Review: returnedById[x.Row.Id]))
            .OrderByDescending(x => x.Review.DecidedAtUtc ?? x.Review.SubmittedAtUtc).ThenByDescending(x => x.Stamped.Row.RecordNumber)
            .Select(x => ReturnedIncident(x.Stamped, x.Review, me))
            .Concat(Newest(startedDrafts))
            .Take(Rows)
            .ToList();

        // Recent: every other record the user created or changed. A record in the drafts section's reach (a draft the user
        // started, a report returned to them) is left out, so no record is in both.
        var recent = new List<MyWorkItemDto>();
        recent.AddRange((await MineLastWorkedFirst(WithMyLastChange(
                    incidents.Where(r => !((r.CreatedBy == me || (r.CreatedBy == Guid.Empty && startedForMe.Contains(r.Id))) && r.Status == Draft)
                                         && !returnedIds.Contains(r.Id)), myIncidentChanges), me)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Incident(x, me)));
        recent.AddRange((await MineLastWorkedFirst(WithMyLastChange(
                    arrests.Where(r => !(r.CreatedBy == me && r.Status == Draft)), myArrestChanges), me)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Arrest(x, me)));
        recent.AddRange((await MineLastWorkedFirst(WithMyLastChange(
                    citations.Where(r => !(r.CreatedBy == me && !r.IsIssued)), myCitationChanges), me)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Citation(x, me)));
        // Names are the jurisdiction's shared index; a name merged into another is no longer a record of its own.
        recent.AddRange((await MineLastWorkedFirst(WithMyLastChange(
                    db.NameReadModels.AsNoTracking()
                        .WhereVisibleTo(access)
                        .Where(r => r.JurisdictionId == jurisdictionId && r.MergedIntoNameId == null),
                    MyChanges(UserRecordChangeTypes.Name)), me)
                .Take(Rows).ToListAsync(cancellationToken))
            .Select(x => Name(x, me)));

        var shown = Newest(recent).Take(Rows).ToList();
        // Victim pseudonyms (roadmap 1.27): an incident's description naming one, replaced for a caller who may not see the name.
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser,
            drafts.Concat(shown).Where(x => x.RecordType == "Incident").Select(x => (Guid?)x.RecordId), cancellationToken);
        MyWorkItemDto Screened(MyWorkItemDto x) =>
            x.RecordType == "Incident" ? x with { Description = screens.For(x.RecordId).Text(x.Description) } : x;
        return new MyRecentWorkDto(drafts.Select(Screened).ToList(), draftCount, toFinishCount, shown.Select(Screened).ToList());
    }

    /// <summary>
    /// Each row with the user's own last change to it, as the per-user store keeps it (null when it keeps none). The store
    /// holds one row per user, agency and record, so a record is never read twice.
    /// </summary>
    private static IQueryable<Stamped<T>> WithMyLastChange<T>(IQueryable<T> rows, IQueryable<UserRecordChange> myChanges)
        where T : class, IStampedReadModel =>
        from r in rows
        join c in myChanges on r.Id equals c.RecordId into changes
        from c in changes.DefaultIfEmpty()
        select new Stamped<T> { Row = r, MyChangeAtUtc = c == null ? null : c.LastChangedAtUtc };

    /// <summary>
    /// The user's own rows: they created the record or changed it. The one they worked on last comes first, by their last
    /// change, else their creation (as <see cref="LastActivity"/> says it), never by anyone else's.
    /// </summary>
    private static IQueryable<Stamped<T>> MineLastWorkedFirst<T>(IQueryable<Stamped<T>> rows, Guid me)
        where T : class, IStampedReadModel =>
        LastWorkedFirst(rows.Where(x => x.Row.CreatedBy == me || x.MyChangeAtUtc != null));

    private static IQueryable<Stamped<T>> LastWorkedFirst<T>(IQueryable<Stamped<T>> rows)
        where T : class, IStampedReadModel =>
        rows.OrderByDescending(x => x.MyChangeAtUtc ?? x.Row.CreatedAtUtc)
            .ThenByDescending(x => x.Row.RecordNumber);

    private static IEnumerable<MyWorkItemDto> Newest(IEnumerable<MyWorkItemDto> items) =>
        items.OrderByDescending(i => i.ActivityAtUtc).ThenBy(i => i.RecordType, StringComparer.Ordinal).ThenByDescending(i => i.RecordNumber);

    /// <summary>
    /// What the user last did to a record: their last change as the per-user store keeps it
    /// (<paramref name="myChangeAtUtc"/>), the same whoever changed the record since, else its creation. A change within a
    /// minute of their own create is still the create, as the create pages save straight after creating. Only called for a
    /// record the user created or changed, or a draft started for them that nobody created, which is "FromCall" until they
    /// change it (roadmap 1G.0, D17).
    /// </summary>
    internal static (string Activity, DateTime AtUtc) LastActivity(Guid me, Guid createdBy, DateTime createdAtUtc, DateTime? myChangeAtUtc)
    {
        if (myChangeAtUtc is { } atUtc)
            return (createdBy == me && atUtc <= createdAtUtc.AddMinutes(1) ? "Created" : "Changed", atUtc);
        return (createdBy == Guid.Empty ? FromCall : "Created", createdAtUtc);
    }

    private static (string Activity, DateTime AtUtc) LastActivity<T>(Stamped<T> x, Guid me) where T : class, IStampedReadModel =>
        LastActivity(me, x.Row.CreatedBy, x.Row.CreatedAtUtc, x.MyChangeAtUtc);

    private static MyWorkItemDto Incident(Stamped<IncidentReadModel> x, Guid me)
    {
        var r = x.Row;
        var (activity, at) = LastActivity(x, me);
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
    /// A report returned to the user. They created it or changed it, or made the returned submission; the row shows the
    /// latest of those, so a report they only submitted shows its submission.
    /// </summary>
    private static MyWorkItemDto ReturnedIncident(Stamped<IncidentReadModel> x, IncidentReview review, Guid me)
    {
        var item = Incident(x, me) with { Review = ReviewStatuses.Returned };
        var touched = x.Row.CreatedBy == me || x.MyChangeAtUtc is not null;
        if (review.SubmittedByUserId == me && (!touched || review.SubmittedAtUtc > item.ActivityAtUtc))
            return item with { Activity = "Submitted", ActivityAtUtc = review.SubmittedAtUtc };
        return item;
    }

    private static MyWorkItemDto Arrest(Stamped<ArrestReadModel> x, Guid me)
    {
        var r = x.Row;
        var (activity, at) = LastActivity(x, me);
        return new MyWorkItemDto("Arrest", r.Id, r.RecordNumber, NumberOr(r.ArrestNum, r.RecordNumber), null, r.Status, null, activity, at);
    }

    private static MyWorkItemDto Citation(Stamped<CitationReadModel> x, Guid me)
    {
        var r = x.Row;
        var (activity, at) = LastActivity(x, me);
        return new MyWorkItemDto(
            "Citation", r.Id, r.RecordNumber, NumberOr(r.CitationNum, r.RecordNumber), r.Description, r.IsIssued ? "Issued" : "Pending", null,
            activity, at);
    }

    private static MyWorkItemDto Name(Stamped<NameReadModel> x, Guid me)
    {
        var r = x.Row;
        var (activity, at) = LastActivity(x, me);
        return new MyWorkItemDto("Name", r.Id, r.RecordNumber, NameIdentifier(r), null, null, null, activity, at);
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    /// <summary>"Last, First" for a person, the business name for a business, as the classic recent activity names them.</summary>
    private static string NameIdentifier(NameReadModel r)
    {
        var last = r.LastOrBusinessName.Trim();
        if (string.IsNullOrWhiteSpace(last))
            return $"#{r.RecordNumber}";
        if (r.NameType.Equals("Business", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(r.FirstName))
            return last;
        return $"{last}, {r.FirstName.Trim()}";
    }

    /// <summary>A record's read model with the user's own last change to it from the per-user store, if it keeps one.</summary>
    private sealed class Stamped<T> where T : class, IStampedReadModel
    {
        public T Row { get; set; } = null!;
        public DateTime? MyChangeAtUtc { get; set; }
    }
}
