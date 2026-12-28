using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Requests;

/// <summary>The due windows the request queue filters by (decision D9).</summary>
public static class ReleaseDueWindows
{
    public const string All = "All";
    public const string Overdue = "Overdue";
    public const string DueSoon = "DueSoon";

    /// <summary>Overdue or due soon: the requests that need attention.</summary>
    public const string Attention = "Attention";

    public static readonly IReadOnlyList<string> Values = [All, Overdue, DueSoon, Attention];
}

/// <summary>
/// The records request queue (roadmap 1.19, D9): requests in the statuses asked for (by default every one not closed),
/// sorted by the earliest date that applies, each marked overdue or due soon on today's agency calendar. A date is the
/// earlier of the stored one and the same date worked out on today's calendar, so a calendar change can only bring a
/// deadline forward (D6). Requester details are not in the list.
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.List)]
public sealed record GetReleaseRequestsQuery(
    [property: AuditKeep] IReadOnlyList<string>? Statuses = null,
    [property: AuditKeep] string Due = ReleaseDueWindows.All,
    Guid? AssignedToUserId = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<ReleaseRequestListItemDto>>;

/// <summary>One request in the queue.</summary>
/// <param name="NextDate">The earliest date that applies now: due, ruling submission, promised production or clarification withdrawal.</param>
/// <param name="NextDateKind">
/// What <paramref name="NextDate"/> is: <c>Due</c> (until a response), <c>Decision</c> (the last day to ask for a ruling,
/// after a response that did not), <c>RequesterNotice</c>, <c>RulingSubmission</c>, <c>ProductionPromised</c> or
/// <c>ClarificationWithdrawal</c>, each counting until the step that meets it (D9).
/// </param>
/// <param name="BusinessDaysLeft">Business days from today to <paramref name="NextDate"/>; negative when overdue.</param>
/// <param name="Flag"><c>Overdue</c>, <c>DueSoon</c> or null.</param>
public sealed record ReleaseRequestListItemDto(
    Guid Id,
    string Number,
    DateOnly ReceivedOn,
    string Status,
    string StatusLabel,
    DateOnly? DueOn,
    DateOnly? NextDate,
    string? NextDateKind,
    int? BusinessDaysLeft,
    string? Flag,
    Guid? AssignedToUserId,
    string? AssignedToName,
    string Version,
    // Roadmap 3.4: final letters to the requester that are not marked sent.
    int LettersNotSent = 0) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.ReleaseRequest, Id);
}

/// <summary>One request with its dates, steps and the records it names (roadmap 1.19).</summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(Id))]
public sealed record GetReleaseRequestQuery(Guid Id) : IRequest<ReleaseRequestDto?>;

/// <summary>A dated step on a request.</summary>
public sealed record ReleaseRequestEntryDto(string Kind, string Label, DateOnly? OnDate, string? Note, DateTime AtUtc, string? ByName);

/// <summary>A request's dates, each with the provision it comes from where the state's law sets it.</summary>
public sealed record ReleaseRequestDatesDto(
    DateOnly? DueOn,
    DateOnly? StatutoryDueOn,
    string? StatutoryCitation,
    DateOnly? OriginalStatutoryDueOn,
    DateOnly? ProductionDueOn,
    string? ProductionCitation,
    DateOnly? DueOnSetByHand,
    DateOnly? TargetDueOn,
    DateOnly? RulingSubmissionDueOn,
    string? RulingSubmissionCitation,
    DateOnly? ProductionPromisedOn,
    DateOnly? ClarificationSentOn,
    string? ClarificationMethod,
    DateOnly? ClarificationWithdrawalOn,
    DateOnly ClockStartsOn,
    DateOnly? NextDate,
    string? NextDateKind,
    int? BusinessDaysLeft,
    string? Flag);

/// <summary>An incident a request names, as the request page lists it.</summary>
public sealed record ReleaseIncidentRefDto(Guid Id, long RecordNumber, string IncidentNumber);

/// <param name="IncidentIds">The incidents the request names; null when the caller cannot read incidents (never shown as none).</param>
/// <param name="Incidents">The same incidents with their numbers, in record-number order; null with <paramref name="IncidentIds"/>.</param>
public sealed record ReleaseRequestDto(
    Guid Id,
    string Number,
    string RequesterName,
    string? RequesterOrganization,
    string? RequesterContact,
    string RequesterKind,
    DateTime ReceivedAtUtc,
    DateOnly ReceivedOn,
    string ReceivedVia,
    DateOnly? PostmarkedOn,
    string Description,
    string Status,
    string StatusLabel,
    string? Disposition,
    string? ClosingSummary,
    DateTime? ClosedAtUtc,
    Guid? AssignedToUserId,
    string? AssignedToName,
    ReleaseRequestDatesDto Dates,
    IReadOnlyList<ReleaseRequestEntryDto> Entries,
    IReadOnlyList<Guid>? IncidentIds,
    string? LawName,
    string Version,
    // Roadmap 1.19 PR 3a: the copies prepared under the request, of incidents the caller can see; null without
    // incident.read, never shown as none.
    IReadOnlyList<Copies.ReleaseCopySummaryDto>? Copies = null,
    // D8: an issued copy withholds under a code that needs a ruling, and none is recorded as requested; the warning text.
    string? RulingNeeded = null,
    // D8: the ruling was requested after the law's date.
    bool RulingRequestedLate = false,
    IReadOnlyList<ReleaseIncidentRefDto>? Incidents = null,
    // Roadmap 3.4: the letters written to the requester under the request, and the kinds the agency's state offers.
    IReadOnlyList<Letters.ReleaseLetterSummaryDto>? Letters = null,
    IReadOnlyList<Letters.ReleaseLetterKindDto>? LetterKinds = null,
    // Roadmap 3.4, part "Fees": what the request costs, what was paid, and what the state's law allows now.
    Fees.ReleaseFeesDto? Fees = null);

/// <summary>The agency's nonbusiness weekdays in a range, with why each is one, for the screens' date hints.</summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.Reference)]
public sealed record GetReleaseCalendarQuery(DateOnly From, DateOnly To) : IRequest<IReadOnlyList<ReleaseNonBusinessDayDto>>;

public sealed record ReleaseNonBusinessDayDto(DateOnly Date, string Reason);

public sealed class GetReleaseRequestsValidator : AbstractValidator<GetReleaseRequestsQuery>
{
    public GetReleaseRequestsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleForEach(x => x.Statuses).Must(s => ReleaseRequests.Statuses.Contains(s))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseRequests.Statuses)}.");
        RuleFor(x => x.Due).Must(d => ReleaseDueWindows.Values.Contains(d))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseDueWindows.Values)}.");
    }
}

public sealed class GetReleaseRequestValidator : AbstractValidator<GetReleaseRequestQuery>
{
    public GetReleaseRequestValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class GetReleaseCalendarValidator : AbstractValidator<GetReleaseCalendarQuery>
{
    public GetReleaseCalendarValidator()
    {
        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From);
        RuleFor(x => x).Must(x => x.To.DayNumber - x.From.DayNumber <= 400).WithMessage("Ask for at most 400 days at a time.");
    }
}

/// <summary>The dates of a request as they stand today (D6, D9).</summary>
internal static class ReleaseRequestClock
{
    /// <summary>The request's due date until a response: the earliest of the law's dates, the agency's target and the clerk's date.</summary>
    public const string Due = "Due";
    /// <summary>After a response that did not ask for a ruling, the law's last day to ask for one (Texas: 552.301(b)), while it lasts.</summary>
    public const string Decision = "Decision";
    /// <summary>After a ruling request, the written notice to the requester (Texas: by the 10th business day, 552.301(d)).</summary>
    public const string RequesterNotice = "RequesterNotice";
    public const string RulingSubmission = "RulingSubmission";
    public const string ProductionPromised = "ProductionPromised";
    public const string ClarificationWithdrawal = "ClarificationWithdrawal";

    /// <summary>The earlier of two dates, either of which may be missing.</summary>
    private static DateOnly? Earlier(DateOnly? a, DateOnly? b) =>
        a is null ? b : b is null ? a : a < b ? a : b;

    /// <summary>
    /// The request's dates today, and the next one still to be met: each date counts until the step that meets it is
    /// recorded (D9). The law's dates are the earlier of the stored date and the same date on today's calendar; the
    /// agency's target and the clerk's date are as stored, so a later settings change moves nothing.
    /// <list type="bullet">
    /// <item>Until a response (a ruling requested, a previous determination, a later production date certified, a copy
    /// issued or a no-records notice), the due date.</item>
    /// <item>After a response that did not ask for a ruling, the law's last day to ask for one, until it passes (after
    /// it, withholding needs D8's warning, not the queue).</item>
    /// <item>After a ruling request, the notice to the requester until it is recorded, and the ruling submission date
    /// until the information is sent.</item>
    /// <item>A certified date until a copy is issued after it; a clarification's withdrawal date while it waits.</item>
    /// </list>
    /// </summary>
    /// <returns>
    /// The due date, the ruling submission date, the law's decision date (<c>LawDueOn</c>, Texas 552.301(b)) and production
    /// date (<c>ProductionDueOn</c>, 552.221(d)) as they stand today, and the next date with its kind, business days left
    /// and flag.
    /// </returns>
    public static (DateOnly? DueOn, DateOnly? RulingDueOn, DateOnly? NextDate, string? Kind, int? DaysLeft, string? Flag,
        DateOnly? LawDueOn, DateOnly? ProductionDueOn) Now(ReleaseRequest r, ReleaseSettings settings, DateOnly today)
    {
        var policy = settings.Policy;
        var lawDue = Earlier(r.StatutoryDueOn, r.StatutoryDueOn is null ? null : policy.StatutoryDueOn(r.ClockStartsOn));
        var production = Earlier(r.ProductionDueOn, r.ProductionDueOn is null ? null : policy.ProductionDueOn(r.EarliestReceipt));
        var due = Earlier(r.DueOn, Earlier(Earlier(lawDue, production), Earlier(r.TargetDueOn, r.DueOnSetByHand)));
        var ruling = r.RulingSubmissionDueOn is null ? null : Earlier(r.RulingSubmissionDueOn, policy.RulingSubmissionDueOn(r.ClockStartsOn));
        if (r.IsClosed)
            return (due, ruling, null, null, null, null, lawDue, production);

        bool Has(params string[] kinds) => r.Entries.Any(e => kinds.Contains(e.Kind));
        var rulingAsked = r.RulingWasRequested;
        var responded = rulingAsked || Has(ReleaseRequests.PreviousDetermination, ReleaseRequests.ProductionDateCertified,
            ReleaseRequests.CopyIssued, ReleaseRequests.NoRecordsNotice);
        var decisionStillOpen = !rulingAsked && responded && !Has(ReleaseRequests.PreviousDetermination, ReleaseRequests.NoRecordsNotice)
            && lawDue is { } last && last >= today;
        var certifiedAt = r.Entries.Where(e => e.Kind == ReleaseRequests.ProductionDateCertified).Select(e => (DateTime?)e.AtUtc).Max();
        var promiseKept = certifiedAt is { } at && r.Entries.Any(e => e.Kind == ReleaseRequests.CopyIssued && e.AtUtc > at);

        var candidates = new List<(DateOnly? Date, string Kind)>
        {
            (responded ? null : due, Due),
            (decisionStillOpen ? lawDue : null, Decision),
            (rulingAsked && !Has(ReleaseRequests.RequesterNotified) ? lawDue : null, RequesterNotice),
            (rulingAsked && !Has(ReleaseRequests.RulingSubmitted) ? ruling : null, RulingSubmission),
            (promiseKept ? null : r.ProductionPromisedOn, ProductionPromised),
            (r.Status == ReleaseRequests.AwaitingClarification ? r.ClarificationWithdrawalOn : null, ClarificationWithdrawal),
        };
        var next = candidates.Where(c => c.Date is not null).OrderBy(c => c.Date).FirstOrDefault();
        if (next.Date is not { } date)
            return (due, ruling, null, null, null, null, lawDue, production);

        var left = settings.Calendar.BusinessDaysUntil(today, date);
        var flag = date < today ? ReleaseDueWindows.Overdue
            : settings.DueSoonBusinessDays > 0 && left <= settings.DueSoonBusinessDays ? ReleaseDueWindows.DueSoon
            : null;
        return (due, ruling, date, next.Kind, left, flag, lawDue, production);
    }
}

public sealed class GetReleaseRequestsHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserLookupService users)
    : IRequestHandler<GetReleaseRequestsQuery, PagedResult<ReleaseRequestListItemDto>>
{
    /// <summary>How many requests the queue sorts at once; an agency's open requests are far fewer.</summary>
    private const int MaxSorted = 5000;

    public async Task<PagedResult<ReleaseRequestListItemDto>> Handle(GetReleaseRequestsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var statuses = request.Statuses is { Count: > 0 } asked
            ? asked
            : ReleaseRequests.Statuses.Where(s => s != ReleaseRequests.Closed).ToList();

        var query = db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access).Where(r => statuses.Contains(r.Status));
        if (request.AssignedToUserId is { } assignee)
            query = query.Where(r => r.AssignedToUserId == assignee);

        // Closed requests are read newest first; the others are sorted on their dates as they stand today.
        var rows = await query
            .OrderByDescending(r => r.Year).ThenByDescending(r => r.Number)
            .Take(MaxSorted)
            .ToListAsync(cancellationToken);

        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var today = RequestRules.Today(zones, agencyId, DateTime.UtcNow);
        var withDates = rows.Select(r => (Request: r, Clock: ReleaseRequestClock.Now(r, settings, today))).ToList();

        var filtered = request.Due switch
        {
            ReleaseDueWindows.Overdue => withDates.Where(x => x.Clock.Flag == ReleaseDueWindows.Overdue),
            ReleaseDueWindows.DueSoon => withDates.Where(x => x.Clock.Flag == ReleaseDueWindows.DueSoon),
            ReleaseDueWindows.Attention => withDates.Where(x => x.Clock.Flag is not null),
            _ => withDates,
        };
        var ordered = filtered
            .OrderBy(x => x.Clock.NextDate is null ? 1 : 0)
            .ThenBy(x => x.Clock.NextDate)
            .ThenBy(x => x.Request.Year).ThenBy(x => x.Request.Number)
            .ToList();

        var total = ordered.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var pageRows = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var assigneeIds = pageRows.Select(x => x.Request.AssignedToUserId).OfType<Guid>().Distinct().ToList();
        // Names only, never the e-mail address a user with no name set would fall back to.
        IReadOnlyDictionary<Guid, string> names = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(assigneeIds, tenant.GetJurisdictionId(), cancellationToken);

        var notSent = await Letters.ReleaseLetterLists.NotSentAsync(db, pageRows.Select(x => x.Request.Id).ToList(), cancellationToken);
        var items = pageRows.Select(x => new ReleaseRequestListItemDto(
            x.Request.Id, x.Request.DisplayNumber, x.Request.ReceivedOn, x.Request.Status,
            ReleaseRequests.StatusLabel(x.Request.Status, settings.State), x.Clock.DueOn, x.Clock.NextDate, x.Clock.Kind,
            x.Clock.DaysLeft, x.Clock.Flag, x.Request.AssignedToUserId,
            x.Request.AssignedToUserId is { } id ? names.GetValueOrDefault(id) : null,
            x.Request.ContentVersion.ToString(), notSent.GetValueOrDefault(x.Request.Id))).ToList();
        return new PagedResult<ReleaseRequestListItemDto>(items, total, page, request.PageSize);
    }
}

public sealed class GetReleaseRequestHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserLookupService users)
    : IRequestHandler<GetReleaseRequestQuery, ReleaseRequestDto?>
{
    public async Task<ReleaseRequestDto?> Handle(GetReleaseRequestQuery request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var access = db.Access;
        var found = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(access)
            .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken);
        if (found is null)
            return null;

        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var clock = ReleaseRequestClock.Now(found, settings, RequestRules.Today(zones, agencyId, DateTime.UtcNow));
        var state = settings.State;

        var userIds = found.Entries.Select(e => e.ByUserId).Append(found.AssignedToUserId ?? Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(userIds, tenant.GetJurisdictionId(), cancellationToken);

        // Never show a hidden record type as none (rule book): no incident links at all for a caller who cannot read
        // incidents, and of the others only the incidents the caller can see.
        IReadOnlyList<Guid>? incidentIds = null;
        IReadOnlyList<ReleaseIncidentRefDto>? incidents = null;
        if (access.CanReadIncidents)
        {
            var linked = found.RecordLinks.Where(l => l.RecordType == ReleaseCopies.IncidentRecord).Select(l => l.RecordId).ToList();
            incidents = linked.Count == 0 ? [] : await db.Incidents.AsNoTracking().WhereVisibleTo(access)
                .Where(i => linked.Contains(i.Id))
                .OrderBy(i => i.RecordNumber)
                .Select(i => new ReleaseIncidentRefDto(i.Id, i.RecordNumber, i.IncidentNum))
                .ToListAsync(cancellationToken);
            incidentIds = incidents.Select(i => i.Id).ToList();
        }
        // An issued copy that tells of a record sealed since is in neither the copies nor the history, for all but the custodian of records.
        var ofRequest = db.ReleaseCopies.AsNoTracking().WhereVisibleTo(access).Where(c => c.RequestId == found.Id);
        var closed = await Copies.CopyRules.ClosedBySealsAsync(db, ofRequest, cancellationToken);
        var closedSequences = closed.Count == 0 ? [] : await ofRequest.Where(c => closed.Contains(c.Id)).Select(c => c.Sequence).ToListAsync(cancellationToken);
        IReadOnlyList<Copies.ReleaseCopySummaryDto>? copies = null;
        if (access.CanReadIncidents)
        {
            copies = (await Copies.CopyRules.Visible(db).AsNoTracking()
                .Where(c => c.RequestId == found.Id)
                .OrderBy(c => c.Sequence)
                .Select(c => new Copies.ReleaseCopySummaryDto(c.Id, c.Sequence, c.Kind, c.Status, c.RecordId, c.RecordNumber, c.CreatedAtUtc, c.IssuedAtUtc))
                .ToListAsync(cancellationToken))
                .Where(c => !closed.Contains(c.Id)).ToList();
        }

        return new ReleaseRequestDto(
            found.Id, found.DisplayNumber, found.RequesterName, found.RequesterOrganization, found.RequesterContact,
            found.RequesterKind, found.ReceivedAtUtc, found.ReceivedOn, found.ReceivedVia, found.PostmarkedOn, found.Description,
            found.Status, ReleaseRequests.StatusLabel(found.Status, state), found.Disposition, found.ClosingSummary,
            found.ClosedAtUtc, found.AssignedToUserId,
            found.AssignedToUserId is { } a ? names.GetValueOrDefault(a) : null,
            new ReleaseRequestDatesDto(
                clock.DueOn, clock.LawDueOn, state.PublicRecordsDecisionCitation,
                found.OriginalStatutoryDueOn != found.StatutoryDueOn ? found.OriginalStatutoryDueOn : null,
                clock.ProductionDueOn, state.PublicRecordsProductionCitation, found.DueOnSetByHand, found.TargetDueOn, clock.RulingDueOn,
                state.PublicRecordsRulingSubmissionCitation, found.ProductionPromisedOn, found.ClarificationSentOn,
                found.ClarificationMethod, found.ClarificationWithdrawalOn, found.ClockStartsOn, clock.NextDate, clock.Kind,
                clock.DaysLeft, clock.Flag),
            found.Entries.Where(e => !closedSequences.Any(s => ReleaseRequest.NotesIssueOf(e, s))).OrderBy(e => e.AtUtc).Select(e => new ReleaseRequestEntryDto(
                e.Kind, ReleaseRequests.EntryLabel(e.Kind, state), e.OnDate, e.Note, e.AtUtc, names.GetValueOrDefault(e.ByUserId))).ToList(),
            incidentIds, state.PublicRecordsLawName, found.ContentVersion.ToString(), copies,
            found.RulingOutstanding(await db.ReleaseCopies.AsNoTracking().ReadToDecide(db.Access)
                .AnyAsync(c => c.RequestId == found.Id && c.Status == ReleaseCopies.Issued && c.WithholdsUnderRuling, cancellationToken))
                && state.HasPublicInformationAct
                ? $"An issued copy withholds information under an exception that needs an Attorney General decision: request one by {clock.LawDueOn:MM/dd/yyyy} (Gov't Code 552.301(b))."
                : null,
            found.RulingRequestedLate,
            incidents,
            await Letters.ReleaseLetterLists.OfRequestAsync(db, found, cancellationToken),
            Letters.ReleaseLetterLists.Kinds(state),
            await Fees.ReleaseFeeLists.OfRequestAsync(db, users, tenant.GetJurisdictionId(), found, settings,
                RequestRules.Today(zones, agencyId, DateTime.UtcNow), cancellationToken));
    }
}

public sealed class GetReleaseCalendarHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetReleaseCalendarQuery, IReadOnlyList<ReleaseNonBusinessDayDto>>
{
    public async Task<IReadOnlyList<ReleaseNonBusinessDayDto>> Handle(GetReleaseCalendarQuery request, CancellationToken cancellationToken)
    {
        var settings = await ReleaseSettings.ReadAsync(db, RequestRules.RequireAgency(tenant), cancellationToken);
        return settings.Calendar.NonBusinessWeekdays(request.From, request.To)
            .Select(d => new ReleaseNonBusinessDayDto(d.Date, d.Reason)).ToList();
    }
}
