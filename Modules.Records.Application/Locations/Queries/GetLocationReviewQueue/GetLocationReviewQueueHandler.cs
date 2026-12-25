using System.Linq.Expressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;

public sealed class GetLocationReviewQueueHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyWallClock clock)
    : IRequestHandler<GetLocationReviewQueueQuery, PagedResult<LocationReviewQueueItemDto>>
{
    public async Task<PagedResult<LocationReviewQueueItemDto>> Handle(GetLocationReviewQueueQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var tests = await TestsAsync(cancellationToken);
        var asked = request.Reasons is { Count: > 0 } reasons ? reasons : LocationReviewReasons.All;

        var locations = db.LocationReadModels.AsNoTracking().Where(l => l.JurisdictionId == jurisdictionId).WhereVisibleTo(db.Access);
        // The union of what each reason finds, not one condition of them all: the database joins each to the reports, areas or notes it asks about,
        // where an OR would have it look through them again for every location of the jurisdiction.
        var found = SearchPredicates.Union(asked.Distinct().Select(reason => locations.Where(tests[reason]).Select(l => l.Id)))!;
        var (rows, total, page) = await locations
            .Where(l => found.Contains(l.Id))
            .OrderBy(SearchPredicates.FirstWhen(tests[LocationReviewReasons.NoteLapsed]))
            .ThenBy(SearchPredicates.FirstWhen(tests[LocationReviewReasons.NoteDue]))
            .ThenByDescending(l => l.RecordNumber)
            .ThenBy(l => l.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        // Each row's reasons are what the same tests say of it.
        var ids = rows.Select(l => l.Id).ToList();
        var why = ids.ToDictionary(id => id, _ => new List<string>());
        if (ids.Count > 0)
            foreach (var reason in LocationReviewReasons.All)
                foreach (var id in await locations.Where(l => ids.Contains(l.Id)).Where(tests[reason]).Select(l => l.Id).ToListAsync(cancellationToken))
                    why[id].Add(reason);

        var shown = await LocationAddressFormatter.ToDtosAsync(db, currentUser, jurisdictionId, rows, cancellationToken);
        return new PagedResult<LocationReviewQueueItemDto>(
            shown.Select(l => new LocationReviewQueueItemDto(l, why[l.Id])).ToList(), total, page, request.PageSize);
    }

    /// <summary>
    /// What each reason asks of a location. A person's verification settles what a person can see for themselves: that the location is right though the
    /// agency's table does not have it, is no intersection, or is outside every area. It does not give a point where there is none, or review a note.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, Expression<Func<LocationReadModel, bool>>>> TestsAsync(CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var today = DateOnly.FromDateTime(clock.Now);
        var lastLapsed = PremiseNote.LastLapsedReviewDay(
            today, (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).EffectiveInt(ConfigurationKeys.PremiseNoteLapseDays));

        var used = UsedByReports(enteredSinceUtc: null);
        var usedLately = UsedByReports(enteredSinceUtc: DateTime.UtcNow.AddDays(-LocationReviewReasons.RecentDays));

        // The agency's own layers: another's beats say nothing of what this one has to look at.
        var areas = db.LocationAreaAssignments.AsNoTracking().Where(a => a.AgencyId == agencyId);
        var inRange = areas.Where(a => a.Method == AreaAssignmentMethods.AddressRange);
        var inSome = areas.Where(a => a.AreaCode != null);
        var outside = areas.Where(a => a.Method == AreaAssignmentMethods.OutsideAreas).Select(a => a.LocationId);
        var noPoint = areas.Where(a => a.Method == AreaAssignmentMethods.NoCoordinates).Select(a => a.LocationId);

        // The agency filter keeps these to the caller's agency, and a note the caller would not find on the place is not told of here.
        var notes = db.PremiseNotes.AsNoTracking().Where(n => n.RemovedAtUtc == null).WhereReportNotClosedTo(db);
        var lapsed = notes.Where(n => n.ReviewOn <= lastLapsed).Select(n => n.LocationId);
        var due = notes.Where(n => n.ReviewOn > lastLapsed && n.ReviewOn < today).Select(n => n.LocationId);

        return new Dictionary<string, Expression<Func<LocationReadModel, bool>>>(StringComparer.Ordinal)
        {
            [LocationReviewReasons.NoteLapsed] = l => lapsed.Contains(l.Id),
            [LocationReviewReasons.NoteDue] = l => due.Contains(l.Id),
            [LocationReviewReasons.Unverified] = l => l.VerificationStatus != LocationVerificationStatuses.Verified
                && usedLately.Contains(l.Id) && !inRange.Any(a => a.LocationId == l.Id),
            [LocationReviewReasons.CoordinatesUnreadable] = l => l.CoordinatesUnreadable,
            [LocationReviewReasons.PossibleIntersection] = l => l.VerificationStatus != LocationVerificationStatuses.Verified
                && l.Kind == LocationKinds.Address && (l.StreetNumber == null || l.StreetNumber.Trim() == "")
                && (l.StreetAddress.Contains("&") || l.StreetAddress.Contains("/")
                    || l.StreetAddress.ToLower().Contains(" and ") || l.StreetAddress.ToLower().Contains(" at ")),
            [LocationReviewReasons.NoCoordinates] = l => noPoint.Contains(l.Id) && used.Contains(l.Id),
            [LocationReviewReasons.OutsideAreas] = l => l.VerificationStatus != LocationVerificationStatuses.Verified
                && outside.Contains(l.Id) && !inSome.Any(a => a.LocationId == l.Id) && used.Contains(l.Id),
        };
    }

    /// <summary>
    /// The locations of the agency's reports, or of those entered since then, among those the caller may open and that are not deleted: where the report says it
    /// happened, not where a person on it lives, which would tie the two.
    /// </summary>
    private IQueryable<Guid> UsedByReports(DateTime? enteredSinceUtc)
    {
        var access = db.Access;
        return db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
            .Where(r => r.LocationId != null && !r.IsDeleted && (enteredSinceUtc == null || r.CreatedAtUtc >= enteredSinceUtc)).Select(r => r.LocationId!.Value)
            .Concat(db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(r => r.LocationId != null && (enteredSinceUtc == null || r.CreatedAtUtc >= enteredSinceUtc)).Select(r => r.LocationId!.Value))
            .Concat(db.CitationReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(r => r.LocationId != null && (enteredSinceUtc == null || r.CreatedAtUtc >= enteredSinceUtc)).Select(r => r.LocationId!.Value))
            .Concat(db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(r => r.LocationId != null && !r.IsDeleted && (enteredSinceUtc == null || r.CreatedAtUtc >= enteredSinceUtc)).Select(r => r.LocationId!.Value));
    }
}
