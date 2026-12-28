using Modules.Records.Application.Release.Pseudonyms;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Officers;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases;

/// <summary>
/// The case page's whole case (<see cref="CaseDetailDto"/>): its summary row, history, activity log, tasks, screening,
/// solvability and approval state. Shared by the case on an incident (by the incident's record number) and the case by
/// its own id (1.25 slice D), so the two answer the same.
/// </summary>
internal static class CaseDetailReader
{
    /// <summary>
    /// The detail of the case <paramref name="row"/> shows, which the caller found through
    /// <see cref="AgencyScopeExtensions.WhereVisibleTo(IQueryable{CaseReadModel}, RecordAccess)"/>; null when the case
    /// itself is gone.
    /// </summary>
    /// <param name="asRecorded">For a print, which substitutes victim pseudonyms itself (roadmap 1.27): nothing screened.</param>
    public static async Task<CaseDetailDto?> ReadAsync(
        IApplicationDbContext db, IUserLookupService users, ICurrentUserContext currentUser, CaseReadModel row, CancellationToken cancellationToken,
        bool asRecorded = false)
    {
        // History lives on the aggregate (append-only child tables); the agency filter applies here too. A case on a
        // deleted incident follows it (roadmap 1.3, D30).
        var source = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.Id == row.Id, cancellationToken);
        if (source is null || await CaseVisibility.IsHiddenAsDeletedAsync(db, source.IncidentId, cancellationToken))
            return null;

        var activities = await db.CaseActivities.AsNoTracking()
            .Where(a => a.CaseId == source.Id)
            .OrderByDescending(a => a.PerformedOnUtc)
            .ThenByDescending(a => a.LoggedOnUtc)
            .ToListAsync(cancellationToken);

        // Open tasks first, soonest due; then finished ones, latest first.
        var tasks = (await db.CaseTasks.AsNoTracking()
                .Where(t => t.CaseId == source.Id)
                .ToListAsync(cancellationToken))
            .OrderBy(t => t.IsOpen ? 0 : 1)
            .ThenBy(t => t.IsOpen ? t.DueOn.DayNumber : -(t.CompletedOnUtc ?? t.CancelledOnUtc ?? t.AssignedOnUtc).Ticks)
            .ThenBy(t => t.AssignedOnUtc)
            .ToList();

        var assessments = await db.CaseSolvabilityAssessments.AsNoTracking()
            .Where(a => a.CaseId == source.Id)
            .OrderByDescending(a => a.AssessedOnUtc)
            .ToListAsync(cancellationToken);

        var incidentFacts = await db.Incidents.AsNoTracking()
            .Where(i => i.Id == source.IncidentId)
            .Select(i => new { i.ExceptionalClearance, i.ExceptionalClearanceDate })
            .FirstOrDefaultAsync(cancellationToken);
        var reportedBy = await ReportWriters.OfAsync(db, source.IncidentId, cancellationToken);

        var userIds = source.Assignments
            .SelectMany(a => new[] { a.FromUserId, a.ToUserId, (Guid?)a.ByUserId })
            .Concat(source.StatusChanges.Select(s => (Guid?)s.ByUserId))
            .Concat(activities.SelectMany(a => new[] { (Guid?)a.PerformedByUserId, a.StruckByUserId }))
            .Concat(tasks.SelectMany(t => new[] { (Guid?)t.AssigneeUserId, t.AssignedByUserId, t.CompletedByUserId, t.CancelledByUserId }))
            .Concat(assessments.Select(a => (Guid?)a.AssessedByUserId))
            .Concat(source.ClosureRequests.SelectMany(r => new[] { (Guid?)r.RequestedByUserId, r.DecidedByUserId }))
            .Append(source.ScreenedByUserId)
            .Append(source.PrimaryInvestigatorUserId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value);
        var names = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        var units = await CaseListMapper.UnitLabelsAsync(
            db, source.Assignments.Select(a => a.UnitId).Append(source.AssignedUnitId), cancellationToken);

        string Name(Guid? id) => id is { } v ? names.GetValueOrDefault(v) ?? "Unknown user" : "nobody";

        var history = new List<(DateTime On, int Order, CaseHistoryEntryDto Entry)>();
        foreach (var a in source.Assignments)
        {
            var title = (a.FromUserId, a.ToUserId) switch
            {
                (null, { } to)    => $"Assigned to {Name(to)}",
                ({ } from, { } to) when from == to => $"Unit changed for {Name(to)}",
                ({ } from, { } to) => $"Reassigned from {Name(from)} to {Name(to)}",
                ({ } from, null)  => $"Returned to the unassigned queue (was {Name(from)})",
                _                 => "Assignment changed",
            };
            var detail = a.UnitId is { } unit && units.TryGetValue(unit, out var label) ? $"Unit: {label}" : null;
            history.Add((a.OnUtc, 0, new CaseHistoryEntryDto(a.OnUtc, "Assignment", title, detail, a.Reason, a.ByUserId, names.GetValueOrDefault(a.ByUserId))));
        }

        // A filing closed to the reader with its sealed arrest is not told of by the reason its filing or its answer gave a change of status (3.3 B15 g).
        var closedMoments = await CaseFilingSeals.MomentsOfClosedAsync(db, [source.Id], cancellationToken);
        foreach (var s in source.StatusChanges)
        {
            var title = s.FromStatus is null
                ? "Case opened"
                : $"{CaseStatuses.Label(s.FromStatus.Value)} → {CaseStatuses.Label(s.ToStatus)}";
            var detail = s.Disposition is null ? null : CaseDispositions.Label(s.Disposition);
            history.Add((s.OnUtc, 1, new CaseHistoryEntryDto(s.OnUtc, "Status", title, detail, closedMoments.Contains((source.Id, s.OnUtc)) ? null : s.Reason, s.ByUserId, names.GetValueOrDefault(s.ByUserId))));
        }

        if (source.ScreeningDecision is { } decision && source.ScreenedAtUtc is { } screenedAt && source.ScreenedByUserId is { } screenedBy)
        {
            var (title, detail) = decision == CaseScreening.Declined
                ? ("Screened out: not assigned for follow-up", CaseScreening.DeclineReasonLabel(source.ScreeningDeclineReason))
                : ("Screened in for follow-up", (string?)null);
            // Ordered below the assignment and status change it led to (the timeline is newest first).
            history.Add((screenedAt, -1, new CaseHistoryEntryDto(screenedAt, "Screening", title, detail, null, screenedBy, names.GetValueOrDefault(screenedBy))));
        }

        // One-step suspensions and closures are the status change itself; a request that waited
        // shows who asked and who decided.
        foreach (var r in source.ClosureRequests.Where(r => !r.WasSelfDecided))
        {
            var kind = CaseClosureRequests.KindLabel(r.Kind);
            var asked = r.Kind == CaseClosureRequests.Suspend ? "Asked to suspend" : "Asked to close";
            history.Add((r.RequestedAtUtc, 2, new CaseHistoryEntryDto(
                r.RequestedAtUtc, "Approval", asked, CaseDispositions.Label(r.Disposition), r.Reason,
                r.RequestedByUserId, names.GetValueOrDefault(r.RequestedByUserId))));

            if (r.DecidedAtUtc is not { } decidedAt || r.DecidedByUserId is not { } decidedBy)
                continue;
            var title = r.Outcome switch
            {
                CaseClosureRequests.Approved => $"{char.ToUpperInvariant(kind[0])}{kind[1..]} approved",
                CaseClosureRequests.Returned => $"Request for {kind} returned",
                _                            => $"Request for {kind} withdrawn",
            };
            // Below the status change an approval leads to, and the reassignment a withdrawal follows.
            history.Add((decidedAt, -2, new CaseHistoryEntryDto(
                decidedAt, "Approval", title, null, r.DecisionNote, decidedBy, names.GetValueOrDefault(decidedBy))));
        }

        foreach (var a in assessments)
        {
            var codes = a.FactorCodes;
            var detail = codes.Count == 0 ? "None of the factors" : string.Join(", ", codes.Select(SolvabilityFactors.Label));
            history.Add((a.AssessedOnUtc, 3, new CaseHistoryEntryDto(
                a.AssessedOnUtc, "Solvability", $"Solvability factors recorded ({codes.Count})", detail, null,
                a.AssessedByUserId, names.GetValueOrDefault(a.AssessedByUserId))));
        }

        // Only what the reader can read (roadmap 1.3): an arrest of a switched-off module is not mentioned, and a deleted
        // arrest or citation is not one the case can be cleared by (D30).
        var access = db.Access;
        var hasArrest = access.CanReadArrests && await LiveIncidentLinks.Arrests(db)
            .AnyAsync(l => l.IncidentId == source.IncidentId, cancellationToken);
        var hasCitation = access.CanReadCitations && await LiveIncidentLinks.Citations(db)
            .AnyAsync(l => l.IncidentId == source.IncidentId, cancellationToken);

        var typeLabels = await CaseTaskQueries.TypeLabelsAsync(
            db, source.AgencyId, activities.Select(a => a.TypeCode).Concat(tasks.Select(t => t.TypeCode)), cancellationToken);

        // A reader who sees the case only through the unit it is assigned to may not see its incident (owner, 6 December 2026):
        // the supplements an entry links are the incident's, so the entry is shown without them, and the screens leave out
        // what needs the incident (IncidentHidden).
        var incidentHidden = await CaseVisibility.IsIncidentHiddenAsync(db, source.IncidentId, cancellationToken);
        var narrativeIds = incidentHidden ? [] : activities.Where(a => a.NarrativeId.HasValue).Select(a => a.NarrativeId!.Value).Distinct().ToList();
        var narratives = narrativeIds.Count == 0
            ? new Dictionary<Guid, (long RecordNumber, string Title)>()
            : (await db.Narratives.AsNoTracking()
                .Where(n => narrativeIds.Contains(n.Id))
                .Select(n => new { n.Id, n.RecordNumber, n.Title })
                .ToListAsync(cancellationToken))
                .ToDictionary(n => n.Id, n => (n.RecordNumber, n.Title));
        // Victim pseudonyms (roadmap 1.27): a title naming one is shown with it replaced to a caller who may not see it, as
        // is the case's own free text (below), as the case print does.
        if (!asRecorded)
        {
            var shownTitles = await ScreenPseudonyms.TitlesAsync(db, currentUser, narratives.ToDictionary(n => n.Key, n => n.Value.Title), cancellationToken);
            narratives = narratives.ToDictionary(n => n.Key, n => (n.Value.RecordNumber, shownTitles.GetValueOrDefault(n.Key, n.Value.Title)));
        }

        var activityDtos = activities.Select(a =>
        {
            (long RecordNumber, string Title)? narrative =
                a.NarrativeId is { } nid && narratives.TryGetValue(nid, out var n) ? n : null;
            return new CaseActivityDto(
                a.Id,
                a.TypeCode,
                typeLabels.GetValueOrDefault(a.TypeCode) ?? a.TypeCode,
                a.PerformedOnUtc,
                a.PerformedByUserId,
                names.GetValueOrDefault(a.PerformedByUserId),
                a.LoggedOnUtc,
                a.Summary,
                narrative is null ? null : a.NarrativeId,
                narrative?.RecordNumber,
                narrative?.Title,
                a.IsStruck,
                a.StruckOnUtc,
                a.StruckByUserId is { } struckBy ? names.GetValueOrDefault(struckBy) ?? "Unknown user" : null,
                a.StrikeReason);
        }).ToList();

        CaseClosureRequestDto ToRequestDto(Domain.Entities.CaseClosureRequest r) => new(
            r.Id, r.Kind, r.Disposition, CaseDispositions.Label(r.Disposition), r.Reason,
            r.RequestedByUserId, names.GetValueOrDefault(r.RequestedByUserId), r.RequestedAtUtc,
            r.Outcome, r.DecidedByUserId, r.DecidedByUserId is { } decider ? names.GetValueOrDefault(decider) : null,
            r.DecidedAtUtc, r.DecisionNote, r.ExceptionalClearanceCode, r.ExceptionalClearanceDate);
        var returned = source.ReturnedClosureRequest;
        var approval = new CaseApprovalDto(
            source.PendingClosureRequest is { } waiting ? ToRequestDto(waiting) : null,
            returned is null ? null : ToRequestDto(returned),
            await CaseCommandSupport.AllowsSelfApprovalAsync(db, source.AgencyId, cancellationToken));

        var clock = await CaseCommandSupport.GetClockAsync(db, source.AgencyId, DateTime.UtcNow, cancellationToken);
        var screening = await CaseCommandSupport.GetScreeningSettingsAsync(db, source.AgencyId, cancellationToken);
        var offenses = await CaseListMapper.TopOffensesAsync(db, [source.IncidentId], cancellationToken);

        var arrestTimes = await CaseArrestTimes.AsSeenAsync(
            db, db.CaseReadModels.AsNoTracking().WhereVisibleTo(access).Where(c => c.Id == row.Id), cancellationToken);

        var (suggested, suggestionReasons) = Suggestions(hasArrest, hasCitation);
        CaseSolvabilityAssessmentDto ToAssessmentDto(Domain.Entities.CaseSolvabilityAssessment a) => new(
            a.Id, a.FactorCodes, screening.Weights.Score(a.FactorCodes), a.AssessedOnUtc, a.AssessedByUserId,
            names.GetValueOrDefault(a.AssessedByUserId));
        var solvability = new CaseSolvabilityDto(
            assessments.Count > 0 ? ToAssessmentDto(assessments[0]) : null,
            assessments.Skip(1).Select(ToAssessmentDto).ToList(),
            // Withheld, not "none", when a type that could have suggested factors is hidden from the reader.
            suggested.Count == 0 && (!access.CanReadArrests || !access.CanReadCitations) ? null : suggested,
            suggested.Count == 0 && (!access.CanReadArrests || !access.CanReadCitations) ? null : suggestionReasons,
            SolvabilityFactors.All.ToDictionary(f => f.Code, f => screening.Weights.WeightOf(f.Code)),
            screening.Weights.IsWeighted,
            screening.Weights.MaxScore,
            screening.Threshold,
            reportedBy);

        CaseScreeningDto? screeningDto = source.ScreeningDecision is { } d && source.ScreenedAtUtc is { } at
            ? new CaseScreeningDto(
                d,
                source.ScreeningDeclineReason,
                source.ScreeningDeclineReason is null ? null : CaseScreening.DeclineReasonLabel(source.ScreeningDeclineReason),
                at,
                source.ScreenedByUserId is { } by ? names.GetValueOrDefault(by) : null)
            : null;

        var screens = asRecorded
            ? ScreenPseudonyms.None
            : await ScreenPseudonyms.LoadAsync(db, currentUser, [source.IncidentId], cancellationToken);
        var screen = screens.For(source.IncidentId);
        var summary = await ScreenPseudonyms.SummariesAsync(
            db, screens, [(source.IncidentId, row.IncidentSummary)], CaseReadModel.MaxSummaryLength, cancellationToken);
        return Screened(new CaseDetailDto(
            CaseListMapper.Map(row, names, units, clock, screening, offenses.GetValueOrDefault(source.IncidentId), arrestTimes),
            source.DispositionReason,
            // Withheld, not "no arrest", from a reader who cannot read arrests (the rule book, after #248).
            access.CanReadArrests ? hasArrest : null,
            history.OrderByDescending(h => h.On).ThenByDescending(h => h.Order).Select(h => h.Entry).ToList(),
            activityDtos,
            clock.StalledAfterDays,
            tasks.Select(t => CaseTaskQueries.ToDto(t, typeLabels, names, clock, closedMoments)).ToList(),
            clock.SupplementIntervalDays,
            clock.Today,
            screeningDto,
            solvability,
            approval,
            // The incident's own data: for a reader of incidents (roadmap 1.3). A case reader always is one (CanReadCases
            // needs incident.read); the check keeps the field from outrunning that rule if it ever changes.
            access.CanReadIncidents && incidentFacts?.ExceptionalClearance is { } code
                ? new CaseIncidentClearanceDto(code, incidentFacts.ExceptionalClearanceDate)
                : null,
            incidentHidden), screen, summary(source.IncidentId, row.IncidentSummary));
    }

    /// <summary>
    /// The case's free text as the screen shows it (roadmap 1.27): the incident's summary, activity summaries and strike reasons, history details
    /// and reasons, task instructions and cancel reasons, closure reasons and notes, and the disposition reason, with the
    /// details of a victim with a pseudonym on its incident replaced for a caller who may not see them. None of these is
    /// edited after it is written, so no save sends the replaced text back.
    /// </summary>
    /// <param name="summary">The incident's summary as shown (<see cref="ScreenPseudonyms.SummariesAsync"/>).</param>
    private static CaseDetailDto Screened(CaseDetailDto dto, ScreenSubstitution screen, string? summary)
    {
        if (screen.IsNothing)
            return dto;
        CaseClosureRequestDto? Request(CaseClosureRequestDto? r) =>
            r is null ? null : r with { Reason = screen.Text(r.Reason), DecisionNote = screen.Text(r.DecisionNote) };
        return dto with
        {
            Summary = dto.Summary with
            {
                IncidentSummary = summary ?? dto.Summary.IncidentSummary,
            },
            DispositionReason = screen.Text(dto.DispositionReason),
            History = dto.History.Select(h => h with { Detail = screen.Text(h.Detail), Reason = screen.Text(h.Reason) }).ToList(),
            Activities = dto.Activities.Select(a => a with { Summary = screen.Text(a.Summary) ?? a.Summary, StrikeReason = screen.Text(a.StrikeReason) }).ToList(),
            Tasks = dto.Tasks.Select(t => t with { Instructions = screen.Text(t.Instructions) ?? t.Instructions, CancelReason = screen.Text(t.CancelReason) }).ToList(),
            Approval = dto.Approval with { Pending = Request(dto.Approval.Pending), Returned = Request(dto.Approval.Returned) },
        };
    }

    /// <summary>
    /// What the report itself shows, to pre-fill the checklist. The incident has no involved
    /// persons, vehicles or property yet, so a linked arrest or citation is the only evidence: it
    /// names a suspect and says where they were found.
    /// </summary>
    private static (IReadOnlyList<string> Codes, IReadOnlyList<string> Reasons) Suggestions(bool hasArrest, bool hasCitation)
    {
        if (!hasArrest && !hasCitation)
            return ([], []);

        var reason = hasArrest
            ? "An arrest is linked to the report: the suspect is named and was located."
            : "A citation is linked to the report: the person cited is named and was located.";
        return ([SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated], [reason]);
    }
}
