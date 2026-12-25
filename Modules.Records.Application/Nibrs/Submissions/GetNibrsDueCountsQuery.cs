using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// What a month's submission would take, counted before preparing it (roadmap 1.15, "What a month's submission carries"):
/// never-accepted reports in D3's range, replacements, deletes, and incidents before the agency's start month (D21). By
/// query only: no report is built and no check runs, so a count is what the preparation starts from, not what it sends (a
/// report the check holds, or one rejected and unchanged, which the preparation lists rather than takes, is counted). Like
/// the work queue, it counts only reports whose source record the caller's <c>nibrs.report</c> scope reaches and the caller
/// may read; a Group B report is classified as the agency's, from every record its apprehension holds, then counted for the
/// caller by its primary record. A date is read in the agency's days, from the incident's UTC instant: an incident recorded
/// in another zone near midnight can count in the next or previous month, where the preparation reads its own DE 3. A report
/// the state deleted is not counted: the preparation lists it for the clerk to add rather than taking it.
/// </summary>
[ScopeCheckedInHandler("Counts only the reports whose source record the user's nibrs.report scope covers, as the work queue lists them.")]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.Reference)]
public sealed record GetNibrsDueCountsQuery(int Year, int Month) : IRequest<NibrsDueCountsDto>;

/// <summary>The counts for one month.</summary>
/// <param name="StartMonth">The agency's first NIBRS month (YYYY-MM); null when it is not set, and then nothing new is counted (preparing is refused until it is set).</param>
/// <param name="NewGroupA">Incidents reportable now, never accepted, dated from the start month to the month's last day, not awaiting an outcome at the state.</param>
/// <param name="NewGroupB">Group B reports likewise, dated also no earlier than the previous calendar year's first day (D3 (b)).</param>
/// <param name="Changed">Accepted reports whose record changed since (a replacement), not awaiting an outcome.</param>
/// <param name="DeletionNeeded">Accepted reports the state must delete, not awaiting an outcome.</param>
/// <param name="BeforeStartMonth">Incidents reportable now, never accepted, dated before the start month: never sent from here (D21).</param>
/// <param name="CurrentMonth">The agency's current month (YYYY-MM), the last a submission may be prepared for.</param>
/// <param name="DueOn">The day the month's submission is due: <c>NibrsSubmissionDueDay</c> of the following month.</param>
/// <param name="PastDueMonths">
/// The months (YYYY-MM), from the start month on, whose due day has passed in the agency's days with no submission recorded as
/// sent for them (sent or closed; a withdrawn one never reached the state), newest first; empty while the start month is not
/// set. Whose they are to act on, <c>nibrs.submit</c>'s holders, is the screen's to show (spec, "Report status and the work
/// queue"); they are months, naming no record.
/// </param>
public sealed record NibrsDueCountsDto(
    int Year,
    int Month,
    string? StartMonth,
    int NewGroupA,
    int NewGroupB,
    int Changed,
    int DeletionNeeded,
    int BeforeStartMonth,
    string CurrentMonth,
    DateOnly DueOn,
    IReadOnlyList<string> PastDueMonths);

public sealed class GetNibrsDueCountsValidator : AbstractValidator<GetNibrsDueCountsQuery>
{
    public GetNibrsDueCountsValidator()
    {
        RuleFor(x => x.Month).InclusiveBetween(1, 12).WithMessage("The month is 1 to 12.");
        // The month's last day and the day after it are read, so the last year a date can hold is out of range.
        RuleFor(x => x.Year).InclusiveBetween(NibrsSubmission.FirstReportingYear, DateOnly.MaxValue.Year - 1)
            .WithMessage($"The year is {NibrsSubmission.FirstReportingYear} to {DateOnly.MaxValue.Year - 1}.");
    }
}

public sealed class GetNibrsDueCountsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsDueCountsQuery, NibrsDueCountsDto>
{
    public async Task<NibrsDueCountsDto> Handle(GetNibrsDueCountsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;
        var agencyId = access.AgencyId;
        var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, cancellationToken);
        var scope = access.ScopeFor(Permissions.NibrsReport);

        // Replacements and deletes: the stored status, as the work queue reads it, filtered as the queue filters.
        var states = NibrsDueReports.ChangedOrDeletionNeeded(db, jurisdictionId, agencyId)
            .NotAwaitingOutcome(db, agencyId)
            .WhereVisibleTo(access)
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, s => s.SourceKind == NibrsReportSourceKind.Incident, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, s => s.SourceKind == NibrsReportSourceKind.Arrest, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, s => s.SourceKind == NibrsReportSourceKind.Citation, s => s.SourceId);
        var byStatus = await states.GroupBy(s => s.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var changed = byStatus.FirstOrDefault(s => s.Key == NibrsReportStatus.ChangedSinceAcceptance)?.Count ?? 0;
        var deletionNeeded = byStatus.FirstOrDefault(s => s.Key == NibrsReportStatus.DeletionNeeded)?.Count ?? 0;

        var today = settings.Today(DateTime.UtcNow);
        var currentMonth = NibrsSettings.StartMonth(new DateOnly(today.Year, today.Month, 1));
        var dueOn = NibrsPastDue.DueOn(settings, request.Year, request.Month);
        if (settings.StartMonth is not { } start)
            return new NibrsDueCountsDto(request.Year, request.Month, null, 0, 0, changed, deletionNeeded, 0, currentMonth, dueOn, []);

        var window = NibrsDueWindow.For(start, request.Year, request.Month, today);
        var zone = settings.Nibrs.TimeZone;

        IQueryable<Incident> Incidents() => NibrsDueReports.ReportableIncidents(db, jurisdictionId, agencyId, settings.State)
            .NotHeldByState(db, agencyId, deletedAtStateToo: false)
            .NotAwaitingOutcome(db, agencyId)
            .WhereVisibleTo(access)
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, i => i.Id);

        var newGroupA = window.MonthEnd < window.StartMonth
            ? 0
            : await Incidents().DatedBetween(window.StartMonth, window.MonthEnd, zone).CountAsync(cancellationToken);
        var beforeStart = await Incidents().DatedBefore(window.StartMonth, zone).CountAsync(cancellationToken);
        var newGroupB = await CountGroupBAsync(jurisdictionId, agencyId, settings, window, access, scope, cancellationToken);

        var pastDue = await NibrsPastDue.MonthsAsync(db, jurisdictionId, agencyId, settings, today, cancellationToken);

        return new NibrsDueCountsDto(
            request.Year, request.Month, NibrsSettings.StartMonth(start), newGroupA, newGroupB, changed, deletionNeeded, beforeStart, currentMonth,
            dueOn, pastDue);
    }

    /// <summary>
    /// D3 (b): the window's apprehensions classified as the agency's (system mode: every record of the apprehension decides
    /// its classification, whoever asks), then their primary records counted where the caller may read them.
    /// </summary>
    private async Task<int> CountGroupBAsync(
        Guid jurisdictionId, Guid agencyId, NibrsSubmissionSettings settings, NibrsDueWindow window, RecordAccess access, PermissionScope? scope,
        CancellationToken cancellationToken)
    {
        if (window.MonthEnd < window.GroupBFrom)
            return 0;

        List<NibrsArrestRecord> primaries;
        HashSet<(NibrsReportSourceKind, Guid)> excluded;
        using (SystemAccess.Begin())
        {
            var set = await NibrsArresteeLoader.ForWindowAsync(db, jurisdictionId, window.GroupBFrom, window.MonthEnd, settings.Nibrs, cancellationToken);
            primaries = set.Apprehensions
                .Where(a => NibrsGroupBArrestReport.WhyNotReported(a.Apprehension, a.Report, a.Apprehension.Primary.Kind, a.Apprehension.Primary.Id) is null
                            && window.TakesNewGroupB(a.Apprehension.Primary.ArrestDate))
                .Select(a => a.Apprehension.Primary)
                .ToList();
            var ids = primaries.Select(p => p.Id).ToList();
            excluded = (await db.NibrsReportStates.AsNoTracking()
                    // Any report row: one the state holds is not new, and one it deleted is listed, not taken.
                    .Where(s => s.AgencyId == agencyId && s.SourceKind != NibrsReportSourceKind.Incident && ids.Contains(s.SourceId))
                    .Select(s => new { s.SourceKind, s.SourceId })
                    .ToListAsync(cancellationToken))
                .Select(s => (s.SourceKind, s.SourceId))
                .ToHashSet();
            excluded.UnionWith(await NibrsDueReports.AwaitingOutcomeAsync(db, agencyId, cancellationToken));
        }

        var due = primaries.Where(p => !excluded.Contains((NibrsReportSources.FromArrestKind(p.Kind), p.Id))).ToList();
        var arrestIds = due.Where(p => p.Kind == NibrsArrestSourceKind.Arrest).Select(p => p.Id).ToList();
        var citationIds = due.Where(p => p.Kind == NibrsArrestSourceKind.Citation).Select(p => p.Id).ToList();

        // Counted for the caller: only what they may read and their nibrs.report scope reaches.
        var arrests = arrestIds.Count == 0 ? 0 : await db.Arrests.AsNoTracking()
            .Where(a => arrestIds.Contains(a.Id))
            .WhereVisibleTo(access)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, a => a.Id)
            .CountAsync(cancellationToken);
        var citations = citationIds.Count == 0 ? 0 : await db.Citations.AsNoTracking()
            .Where(c => citationIds.Contains(c.Id))
            .WhereVisibleTo(access)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, c => c.Id)
            .CountAsync(cancellationToken);
        return arrests + citations;
    }
}

/// <summary>
/// Which months are past due, for the submissions' own page and for the interface monitor (roadmap 1G.0 PR 16). They are months: they name no record, and
/// nothing of a record says that one is due.
/// </summary>
internal static class NibrsPastDue
{
    /// <summary>The day a month's submission is due: the agency's due day (1 to 28) of the following month.</summary>
    public static DateOnly DueOn(NibrsSubmissionSettings settings, int year, int month)
    {
        var next = new DateOnly(year, month, 1).AddMonths(1);
        return new DateOnly(next.Year, next.Month, settings.DueDay);
    }

    /// <summary>
    /// The months (YYYY-MM) from the start month whose due day is before today with no sent or closed submission, newest first (spec,
    /// "Report status and the work queue": a month is due once its due day has passed with no sent submission for it). None while the start month is not set.
    /// </summary>
    public static async Task<IReadOnlyList<string>> MonthsAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, NibrsSubmissionSettings settings, DateOnly today, CancellationToken cancellationToken)
    {
        if (settings.StartMonth is not { } start)
            return [];
        var sent = (await db.NibrsSubmissions.AsNoTracking()
                .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                            && (s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed))
                .Select(s => new { s.ReportingYear, s.ReportingMonth })
                .Distinct()
                .ToListAsync(cancellationToken))
            .Select(s => (s.ReportingYear, s.ReportingMonth))
            .ToHashSet();
        var months = new List<string>();
        for (var month = new DateOnly(start.Year, start.Month, 1); DueOn(settings, month.Year, month.Month) < today; month = month.AddMonths(1))
        {
            if (!sent.Contains((month.Year, month.Month)))
                months.Add(NibrsSettings.StartMonth(month));
        }

        months.Reverse();
        return months;
    }
}
