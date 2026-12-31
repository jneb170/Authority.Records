using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.PremiseNotes;

/// <summary>
/// The hazard notes on a place as the caller sees them (roadmap 1.12, D17): their own agency's, and those other agencies in the jurisdiction
/// share. Null when the location is not there. A protected person's name in one is hidden as in the location's own comments. One learned from a report
/// that a court sealed or removed is among them for a custodian of records alone (<see cref="PremiseNoteSeals"/>); one from a report closed to them for another reason is, without the
/// report: officers need the warning.
/// </summary>
/// <param name="IncludePast">The agency's notes that went out of view as well, for whoever may review or remove them: those nobody reviewed, and those removed.</param>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record GetPremiseNotesQuery(Guid LocationId, bool IncludePast = false) : IRequest<PremiseNotesDto?>;

/// <summary>Which of the agency's own notes still stand, by id and nothing they say, for the audit log's values of them.</summary>
internal static class StandingPremiseNotes
{
    public static IQueryable<Guid> Among(IApplicationDbContext db, HashSet<Guid> ids, DateOnly today) =>
        db.PremiseNotes.Where(n => ids.Contains(n.Id) && n.RemovedAtUtc == null && n.ReviewOn > today).Select(n => n.Id);
}

public sealed class GetPremiseNotesHandler : IRequestHandler<GetPremiseNotesQuery, PremiseNotesDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly IAgencyWallClock _clock;

    public GetPremiseNotesHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, ICaseAssigneeDirectory directory,
        IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _directory = directory;
        _clock = clock;
    }

    public async Task<PremiseNotesDto?> Handle(GetPremiseNotesQuery request, CancellationToken cancellationToken)
    {
        if (request.IncludePast && !_currentUser.HasPermission(Permissions.LocationWrite))
            throw new UnauthorizedAccessException("Only someone who may change a location can see its past hazard notes.");

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var location = await _db.Locations.AsNoTracking()
            .Where(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId)
            .Select(l => new { l.Id, l.RecordNumber })
            .FirstOrDefaultAsync(cancellationToken);
        if (location is null)
            return null;

        var today = DateOnly.FromDateTime(_clock.Now);
        var lapseDays = (await AgencySettings.ReadAsync(_db, agencyId, cancellationToken)).EffectiveInt(ConfigurationKeys.PremiseNoteLapseDays);
        var lastLapsed = PremiseNote.LastLapsedReviewDay(today, lapseDays);

        // The agency filter keeps these to the caller's agency.
        var notes = await _db.PremiseNotes.AsNoTracking()
            .Where(n => n.LocationId == location.Id && (request.IncludePast || (n.RemovedAtUtc == null && n.ReviewOn > lastLapsed)))
            .WhereReportNotClosedTo(_db)
            .ToListAsync(cancellationToken);
        var shared = await SharedPremiseNotes.WithAsync(_db, _directory, location.Id, agencyId, cancellationToken);

        var kinds = notes.Count == 0
            ? []
            : (await _db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.PremiseHazard)
                .Select(p => new { p.Value, p.Label, p.SortOrder })
                .ToListAsync(cancellationToken))
                .DistinctBy(p => p.Value).ToDictionary(p => p.Value, StringComparer.Ordinal);
        var sources = await SourcesShownAsync(notes, cancellationToken);

        // What anybody typed of a place is shown as its comments are (roadmap 1.27), another agency's words and the reasons included.
        var typed = notes.SelectMany(n => new[] { n.Remarks, n.RemovedReason }).Concat(shared.Select(n => n.Remarks));
        var words = await ScreenPseudonyms.ForPlacesAsync(
            _db, _currentUser, [PlaceTyped.Saying(location.Id, string.Join('\n', typed))], cancellationToken);

        return new PremiseNotesDto(
            location.Id,
            location.RecordNumber,
            notes
                .OrderBy(n => n.IsRemoved)
                .ThenBy(n => kinds.GetValueOrDefault(n.CategoryCode)?.SortOrder ?? int.MaxValue)
                .ThenByDescending(n => n.WrittenAtUtc)
                .Select(n => new PremiseNoteDto(
                    n.Id,
                    n.CategoryCode,
                    kinds.GetValueOrDefault(n.CategoryCode)?.Label ?? n.CategoryCode,
                    words.Text(location.Id, n.Remarks),
                    n.SourceType,
                    sources.Contains(n.Id) ? n.SourceOwnerType : null,
                    sources.Contains(n.Id) ? n.SourceOwnerId : null,
                    n.ReviewOn,
                    PremiseNote.LapsesOn(n.ReviewOn, lapseDays),
                    n.IsRemoved ? PremiseNoteStates.Removed
                        : n.ReviewOn <= lastLapsed ? PremiseNoteStates.Lapsed
                        : PremiseNote.IsDueOn(n.ReviewOn, today) ? PremiseNoteStates.DueForReview
                        : PremiseNoteStates.Current,
                    n.WrittenAtUtc,
                    n.WrittenByUserId,
                    n.ReviewedAtUtc,
                    n.ReviewedByUserId,
                    n.RemovedAtUtc,
                    n.RemovedByUserId,
                    words.Text(location.Id, n.RemovedReason),
                    words.VersionOf(location.Id, n.ContentVersion, n.Remarks)))
                .ToList(),
            shared
                .Select(n => new SharedPremiseNoteDto(n.CategoryCode, n.Category, words.Text(location.Id, n.Remarks), n.ReviewOn,
                    n.IsDue ? PremiseNoteStates.DueForReview : PremiseNoteStates.Current, n.AgencyName))
                .ToList());
    }

    /// <summary>
    /// The notes whose report this caller is told: one they can open, and on which, as on the incidents it is linked to, nobody's name is hidden from
    /// them. The place can be the home of the person the report is about, and the source would tie the two. Of any other the answer says only that it was a
    /// report. An incident behind a citation that they cannot open changes nothing here, or the answer would tell of it; one behind an arrest does, whose
    /// files tell of it already.
    /// </summary>
    private async Task<HashSet<Guid>> SourcesShownAsync(IReadOnlyList<PremiseNote> notes, CancellationToken cancellationToken)
    {
        var shown = new List<(Guid Note, (string, Guid) Report)>();
        foreach (var note in notes)
            if (note.Source is { } source
                && await AgencyRecordAccess.CanAccessOwnerAsync(_db, source.OwnerType, source.OwnerId, cancellationToken))
                shown.Add((note.Id, (source.OwnerType, source.OwnerId)));
        var hiding = await ScreenPseudonyms.ReportsHidingAVictimAsync(_db, _currentUser, shown.Select(s => s.Report), cancellationToken);
        return shown.Where(s => !hiding.Contains(s.Report)).Select(s => s.Note).ToHashSet();
    }
}
