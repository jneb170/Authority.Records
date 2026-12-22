using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// The agency-local dates a month's submission reads (roadmap 1.15, D3, D19, D21): reporting month M, the agency's first
/// month reported from here, and the start of the previous calendar year, which bounds both the accepted reports
/// re-evaluated live (D19) and the arrests and citations classified for new Group B reports (D3 (b)).
/// </summary>
/// <param name="StartMonth">The first day of <c>NibrsSubmissionStartMonth</c>.</param>
/// <param name="RecentFrom">The first day of the previous calendar year, from the agency's date now.</param>
public sealed record NibrsDueWindow(DateOnly StartMonth, DateOnly MonthStart, DateOnly MonthEnd, DateOnly RecentFrom)
{
    public static NibrsDueWindow For(DateOnly startMonth, int year, int month, DateOnly today)
    {
        var monthStart = new DateOnly(year, month, 1);
        return new NibrsDueWindow(startMonth, monthStart, monthStart.AddMonths(1).AddDays(-1), new DateOnly(today.Year - 1, 1, 1));
    }

    /// <summary>D3 (b): a new Group B report's DE 42 is also on or after the previous calendar year's first day.</summary>
    public DateOnly GroupBFrom => StartMonth > RecentFrom ? StartMonth : RecentFrom;

    /// <summary>D3 (a): a new Group A report's DE 3 falls from the start month to M's last day.</summary>
    public bool TakesNewGroupA(DateOnly date) => date >= StartMonth && date <= MonthEnd;

    /// <summary>D3 (b): a new Group B report's DE 42 falls from <see cref="GroupBFrom"/> to M's last day.</summary>
    public bool TakesNewGroupB(DateOnly date) => date >= GroupBFrom && date <= MonthEnd;

    public bool InMonth(DateOnly date) => date >= MonthStart && date <= MonthEnd;

    /// <summary>D21: a report first dated before the start month is never sent from here.</summary>
    public bool BeforeStart(DateOnly date) => date < StartMonth;
}

/// <summary>
/// What a month's submission takes (roadmap 1.15, D3), as queries, shared by the preparation
/// (<see cref="NibrsSubmissionPreparation"/>) and the due counts (<see cref="GetNibrsDueCountsQuery"/>). Every query is
/// pinned to the jurisdiction and agency given, whatever the context's filters, so background work with jurisdiction-wide
/// filters never reads another agency's records. Each mirrors a predicate the projection decides; the report built
/// decides in the end, so a query may take a little more than is due, never less.
/// </summary>
public static class NibrsDueReports
{
    /// <summary>
    /// D3 (a), the record half: the agency's incidents <see cref="NibrsIncidentReport.WhyNotReported"/> would take (past
    /// Draft, not voided or deleted, with an offense or, where the state has the Texas addendum, a Segment 9 line), but not one
    /// held for a court order.
    /// </summary>
    public static IQueryable<Incident> ReportableIncidents(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, StateProfile state)
    {
        var texas = state.HasTexasNibrsAddendum;
        return db.Incidents.AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && !i.IsDeleted
                        && i.Status != RecordStatus.Draft && i.Status != RecordStatus.Voided
                        && (i.Offenses.Any() || (texas && i.TexasSexOffenses.Any())))
            .WhereNoCourtOrderHolds(db, i => i.Id);
    }

    /// <summary>
    /// Incidents whose DE 3 may fall from <paramref name="from"/> to <paramref name="to"/>: DE 3 is the occurrence date in
    /// the incident's own zone, else the date it was reported (post-MVP item 2), else the date it was created in the
    /// agency's (<c>IncidentNibrsContext</c>), so the UTC
    /// instant is compared with the agency's days widened by <paramref name="marginDays"/> either side. The preparation reads
    /// a day wider and lets each built report's DE 3 decide; the due counts read the agency's days, so an incident recorded
    /// in another zone near midnight may count in the month beside its DE 3's.
    /// </summary>
    public static IQueryable<Incident> DatedBetween(this IQueryable<Incident> query, DateOnly from, DateOnly to, TimeZoneInfo zone, int marginDays = 0)
    {
        var fromUtc = DayStartUtc(from.AddDays(-marginDays), zone);
        var toUtc = DayStartUtc(to.AddDays(1 + marginDays), zone);
        return query.Where(i => (i.OccurredOn ?? i.ReportedOnUtc ?? i.CreatedAt) >= fromUtc && (i.OccurredOn ?? i.ReportedOnUtc ?? i.CreatedAt) < toUtc);
    }

    /// <summary>Incidents whose DE 3 may fall before <paramref name="before"/>, read as <see cref="DatedBetween"/> reads.</summary>
    public static IQueryable<Incident> DatedBefore(this IQueryable<Incident> query, DateOnly before, TimeZoneInfo zone)
    {
        var beforeUtc = DayStartUtc(before, zone);
        return query.Where(i => (i.OccurredOn ?? i.ReportedOnUtc ?? i.CreatedAt) < beforeUtc);
    }

    /// <summary>
    /// Sources the state holds no report of: no report row, or one the state deleted (D3: a report deleted at the state is
    /// treated as never accepted, and listed rather than taken). <paramref name="deletedAtStateToo"/> false leaves the deleted
    /// ones out.
    /// </summary>
    public static IQueryable<Incident> NotHeldByState(this IQueryable<Incident> query, IApplicationDbContext db, Guid agencyId, bool deletedAtStateToo)
    {
        var states = db.NibrsReportStates.AsNoTracking().Where(s => s.AgencyId == agencyId && s.SourceKind == NibrsReportSourceKind.Incident);
        return deletedAtStateToo
            ? query.Where(i => !states.Any(s => s.SourceId == i.Id && s.Status != NibrsReportStatus.Deleted))
            : query.Where(i => !states.Any(s => s.SourceId == i.Id));
    }

    /// <summary>Sources not awaiting an outcome at the state (D16).</summary>
    public static IQueryable<Incident> NotAwaitingOutcome(this IQueryable<Incident> query, IApplicationDbContext db, Guid agencyId)
    {
        var pending = NibrsSubmissionFacts.AwaitingOutcome(db, agencyId).Where(p => p.SourceKind == NibrsReportSourceKind.Incident);
        return query.Where(i => !pending.Any(p => p.SourceId == i.Id));
    }

    /// <summary>D3 (c) and (d): the agency's accepted reports whose stored status asks for a replacement or a delete.</summary>
    public static IQueryable<NibrsReportState> ChangedOrDeletionNeeded(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId) =>
        db.NibrsReportStates.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                        && (s.Status == NibrsReportStatus.ChangedSinceAcceptance || s.Status == NibrsReportStatus.DeletionNeeded));

    /// <summary>
    /// D19: the accepted reports re-evaluated live at every preparation, those whose accepted DE 3 or DE 42
    /// (<see cref="NibrsReportState.AcceptedDate"/>) falls in the agency's current or previous calendar year. Older ones keep
    /// their stored status, which the tracker keeps current.
    /// </summary>
    public static IQueryable<NibrsReportState> Recent(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateOnly recentFrom) =>
        db.NibrsReportStates.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && s.Status != NibrsReportStatus.Deleted
                        && s.AcceptedDate != null && s.AcceptedDate >= recentFrom);

    /// <summary>Report rows not awaiting an outcome at the state (D16).</summary>
    public static IQueryable<NibrsReportState> NotAwaitingOutcome(this IQueryable<NibrsReportState> query, IApplicationDbContext db, Guid agencyId)
    {
        var pending = NibrsSubmissionFacts.AwaitingOutcome(db, agencyId);
        return query.Where(s => !pending.Any(p => p.SourceKind == s.SourceKind && p.SourceId == s.SourceId));
    }

    /// <summary>The sources awaiting an outcome at the state (D16), for a preparation to leave out.</summary>
    public static async Task<HashSet<(NibrsReportSourceKind Kind, Guid Id)>> AwaitingOutcomeAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var rows = await NibrsSubmissionFacts.AwaitingOutcome(db, agencyId)
            .Select(i => new { i.SourceKind, i.SourceId })
            .ToListAsync(cancellationToken);
        return rows.Where(r => r.SourceKind is not null && r.SourceId is not null)
            .Select(r => (r.SourceKind!.Value, r.SourceId!.Value))
            .ToHashSet();
    }

    /// <summary>
    /// The latest item each source had in a submission the state answered or is answering (sent or closed), for D3's
    /// "listed, not taken": a report whose latest item was rejected (or the rejection marked resolved) and whose report is
    /// still the one sent gets the same error again. A withdrawn submission never reached the state, so an earlier
    /// rejection stands behind it.
    /// </summary>
    public static async Task<Dictionary<(NibrsReportSourceKind Kind, Guid Id), NibrsEarlierItem>> LatestSentItemsAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(NibrsReportSourceKind, Guid), NibrsEarlierItem>();
        foreach (var page in sourceIds.Distinct().Chunk(500))
        {
            var rows = await db.NibrsSubmissions.AsNoTracking()
                .Where(s => s.AgencyId == agencyId && (s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed))
                .SelectMany(s => s.Items, (s, i) => new { s.Sequence, i.Held, i.SourceKind, i.SourceId, i.Action, i.Outcome, i.Fingerprint })
                .Where(i => !i.Held && i.SourceId != null && page.Contains(i.SourceId.Value))
                .ToListAsync(cancellationToken);
            foreach (var row in rows.Where(r => r.SourceKind is not null))
            {
                var key = (row.SourceKind!.Value, row.SourceId!.Value);
                if (!result.TryGetValue(key, out var seen) || seen.Sequence < row.Sequence)
                    result[key] = new NibrsEarlierItem(row.Sequence, row.Action, row.Outcome, row.Fingerprint);
            }
        }
        return result;
    }

    /// <summary>
    /// What the next preparation does with a report now (D3, D4), its date window, the start month and its holds aside: a first
    /// report when the state holds no copy (never accepted, or deleted) and the record reports; a replacement when the copy the
    /// state holds has changed; a delete when the record no longer reports it; null when there is nothing to send (not
    /// reported and never accepted, or what the state holds is the report now). As the preparation decides it, from the report
    /// state and the report as it stands.
    /// </summary>
    public static NibrsSubmissionAction? ActionNow(NibrsReportState? state, NibrsReportAssessment current)
    {
        if (state is not { Status: not NibrsReportStatus.Deleted })
            return current.Report is null ? null : NibrsSubmissionAction.Report;
        var (status, _) = state.Evaluate(current);
        return status switch
        {
            NibrsReportStatus.ChangedSinceAcceptance => NibrsSubmissionAction.Replace,
            NibrsReportStatus.DeletionNeeded => NibrsSubmissionAction.Delete,
            _ => null,
        };
    }

    /// <summary>The sources of the rejected items of the agency's submission <paramref name="submissionId"/> (D3 (f), <c>IncludeRejectedFrom</c>).</summary>
    public static async Task<IReadOnlyList<(NibrsReportSourceKind Kind, Guid Id)>> RejectedInAsync(
        IApplicationDbContext db, Guid agencyId, Guid submissionId, CancellationToken cancellationToken)
    {
        var rows = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.Id == submissionId && s.AgencyId == agencyId)
            .SelectMany(s => s.Items)
            .Where(i => !i.Held && i.SourceId != null
                        && (i.Outcome == NibrsSubmissionOutcome.Rejected || i.Outcome == NibrsSubmissionOutcome.Resolved))
            .Select(i => new { i.SourceKind, i.SourceId })
            .ToListAsync(cancellationToken);
        return rows.Where(r => r.SourceKind is not null).Select(r => (r.SourceKind!.Value, r.SourceId!.Value)).ToList();
    }

    /// <summary>
    /// D20 beyond the file's own entries: why a zero report for M would contradict what the state already holds, or null
    /// when nothing does. A report the state holds dated in M (DE 3 or DE 42, as accepted; 028, 029), or one whose accepted
    /// projection recovered property in M (DE 17, 1.10N; owner ruling 4 on #625), read from the stored projection
    /// (<see cref="NibrsReportJson.TryReadAnyVersion"/>, whatever version it was kept with). A report the state deleted is not on its database, so it does not count. Only
    /// a projection accepted on or after M's first day can carry a recovery dated in M (a recovery is entered once it
    /// happens), which bounds the projections read.
    /// </summary>
    public static async Task<string?> ZeroReportConflictAtStateAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateOnly monthStart, DateOnly monthEnd, CancellationToken cancellationToken)
    {
        var held = db.NibrsReportStates.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && s.Status != NibrsReportStatus.Deleted);

        var dated = await held
            .Where(s => s.AcceptedDate != null && s.AcceptedDate >= monthStart && s.AcceptedDate <= monthEnd)
            .Select(s => s.ReportType)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (dated.Contains(NibrsReportType.GroupAIncident))
            return ZeroReportRefusals.IncidentInMonth;
        if (dated.Contains(NibrsReportType.GroupBArrest))
            return ZeroReportRefusals.ArrestInMonth;

        var ids = await held
            .Where(s => s.ReportType == NibrsReportType.GroupAIncident && s.AcceptedOn >= monthStart && s.AcceptedProjection != "")
            .OrderBy(s => s.Id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
        foreach (var page in ids.Chunk(100))
        {
            var projections = await db.NibrsReportStates.AsNoTracking()
                .Where(s => page.Contains(s.Id))
                .Select(s => s.AcceptedProjection)
                .ToListAsync(cancellationToken);
            // Whatever projection version it was accepted under: a recovery date is the same in any.
            if (projections.Select(NibrsReportJson.TryReadAnyVersion).Any(r => RecoversIn(r, monthStart, monthEnd)))
                return ZeroReportRefusals.RecoveryInMonth;
        }

        return null;
    }

    /// <summary>
    /// D20 over what is due, by query, before preparing (roadmap 1.15 PR 4b, the command's up-front refusal): a never-accepted
    /// incident reportable now and dated in M in the agency's days (028), or a never-accepted Group B apprehension dated in M
    /// and in D3 (b)'s window (029), whether or not it already waits at the state (D16: then the state holds it too). A
    /// report the state deleted is another agency's (a referral) or listed, not taken, so it does not count; one the state
    /// holds is <see cref="ZeroReportConflictAtStateAsync"/>'s. Read as the agency's, whatever the caller may see: call it in
    /// system mode. No report is built, so what only a build can tell (a recovery dated in M on a report due, DE 3 read in
    /// the incident's own zone) is left to the preparation, which refuses the zero report then and logs why.
    /// </summary>
    public static async Task<string?> ZeroReportConflictDueAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, NibrsSubmissionSettings settings, NibrsDueWindow window,
        CancellationToken cancellationToken)
    {
        var incident = await ReportableIncidents(db, jurisdictionId, agencyId, settings.State)
            .NotHeldByState(db, agencyId, deletedAtStateToo: false)
            .DatedBetween(window.MonthStart, window.MonthEnd, settings.Nibrs.TimeZone)
            .AnyAsync(cancellationToken);
        if (incident)
            return ZeroReportRefusals.IncidentInMonth;

        if (window.MonthEnd < window.GroupBFrom)
            return null;
        // An apprehension is one person's records of one day, so classifying M alone classifies M's as the window would.
        var from = window.MonthStart > window.GroupBFrom ? window.MonthStart : window.GroupBFrom;
        var set = await NibrsArresteeLoader.ForWindowAsync(db, jurisdictionId, from, window.MonthEnd, settings.Nibrs, cancellationToken);
        var primaries = set.Apprehensions
            .Where(a => NibrsGroupBArrestReport.WhyNotReported(a.Apprehension, a.Report, a.Apprehension.Primary.Kind, a.Apprehension.Primary.Id) is null
                        && window.InMonth(a.Apprehension.Primary.ArrestDate) && window.TakesNewGroupB(a.Apprehension.Primary.ArrestDate))
            .Select(a => a.Apprehension.Primary.Id)
            .ToList();
        foreach (var page in primaries.Chunk(500))
        {
            var withRow = await db.NibrsReportStates.AsNoTracking()
                .Where(s => s.AgencyId == agencyId && s.SourceKind != NibrsReportSourceKind.Incident && page.Contains(s.SourceId))
                .Select(s => s.SourceId)
                .Distinct()
                .CountAsync(cancellationToken);
            if (withRow < page.Length)
                return ZeroReportRefusals.ArrestInMonth;
        }
        return null;
    }

    /// <summary>Whether <paramref name="report"/> recovered property dated from <paramref name="from"/> to <paramref name="to"/> (DE 17).</summary>
    public static bool RecoversIn(INibrsReport? report, DateOnly from, DateOnly to) =>
        report is NibrsIncidentReport incident
        && incident.Property.Any(p => p.Descriptions.Any(d => d.DateRecovered is { } r && r >= from && r <= to));

    /// <summary>The agency's day <paramref name="day"/> begins at this UTC instant; a midnight the clocks skip reads as the hour after.</summary>
    public static DateTime DayStartUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        for (var hour = 0; hour < 3; hour++)
        {
            var candidate = local.AddHours(hour);
            if (!zone.IsInvalidTime(candidate))
                return TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
        }
        return DateTime.SpecifyKind(local, DateTimeKind.Utc);
    }
}

/// <summary>A source's latest item in a submission sent to the state.</summary>
/// <param name="Fingerprint">The report as it was written; null for a delete.</param>
public sealed record NibrsEarlierItem(int Sequence, NibrsSubmissionAction Action, NibrsSubmissionOutcome Outcome, string? Fingerprint)
{
    /// <summary>The state refused it (or the clerk marked the refusal resolved, needing no change).</summary>
    public bool Rejected => Outcome is NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved;

    /// <summary>
    /// D3: this was the report's latest item at the state, it was rejected (or the rejection marked resolved), and sending the
    /// report now as <paramref name="action"/> with <paramref name="currentFingerprint"/> is the file that was refused, so it
    /// gets the same error: listed for the clerk to add, not taken, and the work queue's <c>Rejected</c> kind.
    /// </summary>
    /// <param name="action">What the next preparation does with the report now (<see cref="NibrsDueReports.ActionNow"/>).</param>
    /// <param name="currentFingerprint">The fingerprint of the report as it stands; null when it is not reported.</param>
    public bool RejectedUnchanged(NibrsSubmissionAction action, string? currentFingerprint)
    {
        if (!Rejected)
            return false;
        if (action == NibrsSubmissionAction.Delete || Action == NibrsSubmissionAction.Delete)
            return action == Action;

        // A replacement after a rejected first report sends a delete first: the state held a copy the agency had not recorded
        // (056, 759; recorded since as the state's copy), which the delete clears, so this is not the file that was refused. A
        // first report after a rejected replacement repeats the replacement's report (its delete went through, PR 5's
        // halves), so it is.
        if (action == NibrsSubmissionAction.Replace && Action == NibrsSubmissionAction.Report)
            return false;
        return string.Equals(Fingerprint, currentFingerprint, StringComparison.Ordinal);
    }
}

/// <summary>Why a zero report is not written (D20): neutral words, the FBI errors they repeat (028, 029).</summary>
public static class ZeroReportRefusals
{
    public const string IncidentInMonth =
        "A zero report says nothing happened in the month, but the month has a Group A incident (FBI error 028).";

    public const string ArrestInMonth =
        "A zero report says nothing happened in the month, but the month has a Group B arrest (FBI error 029).";

    public const string RecoveryInMonth =
        "A zero report says nothing happened in the month, but property was recovered in it (DE 17).";

    public const string ReportNotBuilt =
        "A zero report says nothing happened in the month, but a report due could not be built, so whether the month is empty is unknown.";
}
