using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>The daily activity report's definition (D15).</summary>
public static class DailyActivity
{
    public const int Version = 1;

    /// <summary>The longest window a shift may cover.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromHours(24);
}

/// <summary>
/// The daily activity report (roadmap 1.21, D15): for an agency-local date (yesterday when none is given) or a window of
/// up to 24 hours (a shift), the incidents first approved in it, the arrests made, the citations issued and the cases
/// opened and closed, then the drafts still waiting. Each section only for a reader of its type (D11). The records are
/// shown, so it is audited as a List naming every one (D31).
/// </summary>
/// <param name="Date">An agency-local date; with neither this nor a window, yesterday.</param>
/// <param name="From">The window's start, a wall-clock time in the agency's zone.</param>
/// <param name="To">The window's end (not included), a wall-clock time in the agency's zone, at most 24 hours after its start.</param>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetDailyActivityQuery(DateOnly? Date = null, DateTime? From = null, DateTime? To = null) : IRequest<DailyActivityDto>
{
    /// <summary>
    /// As recorded, with no victim pseudonym honoured (roadmap 1.27): for the prints, exports and release copies, which
    /// substitute pseudonyms themselves and must read the same whoever runs them. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

/// <summary>
/// What a briefing reads: each section null where the reader cannot read its type (and named in <c>NotIncluded</c>),
/// never empty in its place (D11).
/// </summary>
public sealed record DailyActivityDto(
    DateOnly? Date,
    DateTime? From,
    DateTime? To,
    DateTime AsOfUtc,
    bool Refreshing,
    IReadOnlyList<DailyIncidentRow>? Incidents,
    IReadOnlyList<DailyArrestRow>? Arrests,
    IReadOnlyList<DailyCitationRow>? Citations,
    IReadOnlyList<DailyCaseRow>? Cases,
    DailyDraftCounts? Drafts,
    IReadOnlyList<ReportWithheld> NotIncluded,
    IReadOnlyList<string> Captions,
    IReadOnlyList<ReportCountingNote> HowCounted) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        (Incidents ?? []).Select(i => new AuditSubject(AuditSubjects.Incident, i.IncidentId, i.RecordNumber))
        .Concat((Arrests ?? []).Select(a => new AuditSubject(AuditSubjects.Arrest, a.ArrestId, a.RecordNumber)))
        .Concat((Citations ?? []).Select(c => new AuditSubject(AuditSubjects.Citation, c.CitationId, c.RecordNumber)))
        .Concat((Cases ?? []).Select(c => AuditSubject.ById(AuditSubjects.Case, c.CaseId)));
}

/// <summary>An incident first approved in the window (D3's approved date).</summary>
/// <param name="OccurredAtUtc">When it occurred; null when no time was entered (its date is <c>OccurredDate</c>).</param>
/// <param name="Offenses">Its Group A offenses that are not unfounded; empty for "No Group A offense".</param>
/// <param name="Address">Its location, for a reader with <c>location.read</c>; null otherwise or when it has none.</param>
public sealed record DailyIncidentRow(
    Guid IncidentId, long RecordNumber, string Number, DateTime ApprovedAtUtc, DateTime EnteredAtUtc, DateOnly OccurredDate,
    DateTime? OccurredAtUtc, bool OccurredEstimated, IReadOnlyList<string> Offenses, string? Address, string? OwningUnit,
    string Status, string ReviewStatus);

/// <summary>An arrest made in the window, under its most serious charge (D8).</summary>
/// <param name="ArrestedAtUtc">When the arrest was made; null when no time was entered (its date is <c>ArrestDate</c>).</param>
/// <param name="Arrestee">The person as the arrest list shows them: the name index's name for a reader of names, else the arrest's own record of the person.</param>
/// <param name="Juvenile">The arrest carries the juvenile restriction. The report's files go further (D12, D15): its CSV withholds, and
/// its PDF marks <c>JUVENILE</c>, an arrest of a person under the adult age by 1.7's test as well (<c>DailyActivityJuveniles</c>).</param>
public sealed record DailyArrestRow(
    Guid ArrestId, long RecordNumber, string Number, DateOnly ArrestDate, DateTime? ArrestedAtUtc, string? Arrestee,
    string? MostSeriousCharge, string Status, bool Juvenile);

/// <summary>A citation issued in the window.</summary>
/// <param name="IssuedAtUtc">When it was issued; null when no time was entered (its date is <c>IssueDate</c>).</param>
public sealed record DailyCitationRow(Guid CitationId, long RecordNumber, string Number, DateOnly IssueDate, DateTime? IssuedAtUtc, string Description);

/// <summary>A case opened or closed in the window.</summary>
/// <param name="Event">"Opened" or "Closed".</param>
public sealed record DailyCaseRow(
    Guid CaseId, long IncidentRecordNumber, string? IncidentNumber, string Event, DateOnly Date, string Status, string? Disposition);

/// <summary>Drafts as the report runs (D2): never counted as fact, counted apart.</summary>
/// <param name="NotSubmitted">Drafts not yet submitted for review (returned ones included).</param>
/// <param name="WaitingForFirstReview">Drafts submitted and waiting for their first review.</param>
public sealed record DailyDraftCounts(int NotSubmitted, int WaitingForFirstReview);

public sealed class GetDailyActivityQueryValidator : AbstractValidator<GetDailyActivityQuery>
{
    public GetDailyActivityQueryValidator()
    {
        RuleFor(q => q).Must(q => q.Date is null || (q.From is null && q.To is null))
            .OverridePropertyName(nameof(GetDailyActivityQuery.Date))
            .WithMessage("Give a date or a window, not both.");
        RuleFor(q => q).Must(q => (q.From is null) == (q.To is null))
            .OverridePropertyName(nameof(GetDailyActivityQuery.From))
            .WithMessage("Give both ends of the window.");
        RuleFor(q => q.Date).InclusiveBetween(ReportLimits.EarliestDate, ReportLimits.LatestDate).When(q => q.Date is not null);
        RuleFor(q => q.From).Must(f => DateOnly.FromDateTime(f!.Value) >= ReportLimits.EarliestDate && DateOnly.FromDateTime(f.Value) <= ReportLimits.LatestDate)
            .When(q => q.From is not null).WithMessage("Give a time within the years reports cover.");
        RuleFor(q => q.To)
            .Must((q, to) => to > q.From && to!.Value - q.From!.Value <= DailyActivity.MaxWindow)
            .When(q => q.From is not null && q.To is not null)
            .WithMessage("The window's end must be after its start, at most 24 hours later.");
    }
}

public sealed class GetDailyActivityHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users) : IRequestHandler<GetDailyActivityQuery, DailyActivityDto>
{
    public async Task<DailyActivityDto> Handle(GetDailyActivityQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!(access.CanReadIncidents || access.CanReadArrests || access.CanReadCitations || access.CanReadCases))
            throw ReportRefusal.Needs(modules, tenant.GetAgencyId(), Permissions.IncidentRead);

        return await StandardReportRuns.Guarded(async () =>
        {
            var now = DateTime.UtcNow;
            // The period is resolved from the request below; the context reads the settings and the readiness.
            var run = await ReportRunContext.CreateAsync(db, tenant, user, modules, users,
                new ReportParameters { Relative = ReportRelativePeriod.Last7Days }, now, cancellationToken);
            var zone = run.Settings.TimeZone;
            var date = request.From is null ? request.Date ?? run.Period.Today.AddDays(-1) : (DateOnly?)null;
            var fromUtc = ToUtc(request.From, zone, nameof(GetDailyActivityQuery.From));
            var toUtc = ToUtc(request.To, zone, nameof(GetDailyActivityQuery.To));
            // Cases keep dates only: a window takes the cases of every local day it touches.
            var caseFrom = date ?? DateOnly.FromDateTime(request.From!.Value);
            var caseTo = date ?? DateOnly.FromDateTime(request.To!.Value.AddTicks(-1));

            var notIncluded = new List<ReportWithheld>();
            var incidents = access.CanReadIncidents
                ? await IncidentsAsync(run, date, fromUtc, toUtc, request.AsRecorded, cancellationToken)
                : Withheld<DailyIncidentRow>(notIncluded, "Incidents", Permissions.IncidentRead);
            var arrests = access.CanReadArrests
                ? await ArrestsAsync(run, date, fromUtc, toUtc, cancellationToken)
                : Withheld<DailyArrestRow>(notIncluded, "Arrests", Permissions.ArrestRead);
            var citations = access.CanReadCitations
                ? await CitationsAsync(run, date, fromUtc, toUtc, cancellationToken)
                : Withheld<DailyCitationRow>(notIncluded, "Citations", Permissions.CitationRead);
            var cases = access.CanReadCases
                ? await CasesAsync(run, caseFrom, caseTo, cancellationToken)
                : Withheld<DailyCaseRow>(notIncluded, "Cases", Permissions.CaseRead);
            var drafts = access.CanReadIncidents ? await DraftsAsync(cancellationToken) : null;

            // Audited as a List naming every record shown (D31): no more than the audit row names, refused rather than cut.
            var shown = (incidents?.Count ?? 0) + (arrests?.Count ?? 0) + (citations?.Count ?? 0) + (cases?.Count ?? 0);
            if (shown > Common.Behaviors.AuditBehavior<object, object>.MaxListSubjects)
                throw new ReportTooLargeException(
                    $"This list would show {shown:N0} records; the most it shows is {Common.Behaviors.AuditBehavior<object, object>.MaxListSubjects:N0}. Choose a shorter window.");

            var captions = new List<string> { ReportLabels.InternalLine };
            if (request.From is not null)
                captions.Add("Arrests and citations with no time entered are left out of a window; cases are listed by the days the window touches.");
            // Victim pseudonyms (roadmap 1.27): as the screen shows the arrestees and the citations' descriptions.
            var report = new DailyActivityDto(
                date, request.From, request.To, now, run.Readiness == ReportFactsStatus.Refreshing,
                incidents, arrests, citations, cases, drafts, notIncluded, captions,
                [new ReportCountingNote(ReportMeasures.IncidentsApproved, ReportMeasures.Get(ReportMeasures.IncidentsApproved).HowCounted)]);
            return request.AsRecorded ? report : await Outputs.DailyActivityPseudonyms.ScreenAsync(db, user, report, cancellationToken);
        });
    }

    /// <summary>
    /// A window's end as an instant: a wall-clock time the agency's clocks skip (the spring-forward hour) or one outside
    /// the calendar once moved to UTC is refused as a validation error, never a server error.
    /// </summary>
    private static DateTime? ToUtc(DateTime? local, TimeZoneInfo zone, string property)
    {
        if (local is not { } value)
            return null;
        var wallClock = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wallClock))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(property,
                "That time does not exist in the agency's time zone: the clocks skip it. Give another.")]);
        try
        {
            return TimeZoneInfo.ConvertTimeToUtc(wallClock, zone);
        }
        catch (ArgumentException)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(property, "Give a time within the calendar.")]);
        }
    }

    private static List<T>? Withheld<T>(List<ReportWithheld> notIncluded, string what, string permission)
    {
        notIncluded.Add(ReportLabels.Withheld(what, permission));
        return null;
    }

    private async Task<List<DailyIncidentRow>> IncidentsAsync(
        ReportRunContext run, DateOnly? date, DateTime? fromUtc, DateTime? toUtc, bool asRecorded, CancellationToken cancellationToken)
    {
        // incidents.approved (D3): the date the report first left Draft, so yesterday's briefing does not change once read.
        var query = db.IncidentFacts.AsNoTracking().WhereVisibleTo(db, run.Access);
        query = date is { } day
            ? query.Where(f => f.ApprovedDate == day)
            : query.Where(f => f.ApprovedAtUtc >= fromUtc!.Value && f.ApprovedAtUtc < toUtc!.Value);
        var facts = await FactRows.ReadAsync(query.OrderBy(f => f.ApprovedAtUtc).ThenBy(f => f.RecordNumber), cancellationToken);
        if (facts.Count == 0)
            return [];

        var ids = facts.Select(f => f.IncidentId).ToList();
        var numbers = await db.Incidents.AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.IncidentNum }).ToDictionaryAsync(i => i.Id, i => i.IncidentNum, cancellationToken);
        var offenses = (await db.OffenseFacts.AsNoTracking().Where(o => ids.Contains(o.IncidentId) && !o.Unfounded)
                .Select(o => new { o.IncidentId, o.OffenseCode, o.Attempted }).ToListAsync(cancellationToken))
            .Where(o => ReportLabels.IsGroupA(o.OffenseCode))
            .ToLookup(o => o.IncidentId, o => ReportLabels.OffenseLabel(o.OffenseCode) + (o.Attempted ? " (attempted)" : string.Empty));
        var addresses = await AddressesAsync(run, facts.Select(f => f.LocationId), asRecorded, cancellationToken);
        var units = await UnitNamesAsync(facts.Select(f => f.OwningUnitId), cancellationToken);

        return facts.Select(f => new DailyIncidentRow(
                f.IncidentId, f.RecordNumber, numbers.GetValueOrDefault(f.IncidentId) ?? string.Empty, f.ApprovedAtUtc, f.EnteredAtUtc,
                f.OccurredDate, f.OccurredHour is null ? null : f.OccurredAtUtc, f.OccurredEstimated, offenses[f.IncidentId].Order(StringComparer.Ordinal).ToList(),
                f.LocationId is { } l ? addresses.GetValueOrDefault(l) : null,
                f.OwningUnitId is { } u ? units.GetValueOrDefault(u) : null,
                f.Status, f.ReviewStatus))
            .ToList();
    }

    private async Task<List<DailyArrestRow>> ArrestsAsync(
        ReportRunContext run, DateOnly? date, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken)
    {
        var query = db.ArrestFacts.AsNoTracking().WhereArrestVisibleTo(db, run.Access);
        query = date is { } day
            ? query.Where(f => f.ArrestDate == day)
            // A shift is a window of instants: an arrest with no time entered (a placeholder midnight, no hour) is not in one.
            : query.Where(f => f.ArrestHour != null && f.ArrestedAtUtc != null && f.ArrestedAtUtc >= fromUtc!.Value && f.ArrestedAtUtc < toUtc!.Value);
        var facts = await FactRows.ReadAsync(query.OrderBy(f => f.ArrestDate).ThenBy(f => f.ArrestedAtUtc).ThenBy(f => f.RecordNumber), cancellationToken);
        if (facts.Count == 0)
            return [];

        var ids = facts.Select(f => f.ArrestId).ToList();
        var arrests = await db.Arrests.AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.ArrestNum, a.NameId }).ToDictionaryAsync(a => a.Id, cancellationToken);
        // As the arrest list shows the person (roadmap 1.3): the name index's name for a reader of names, else the
        // arrest's own record of the person.
        Dictionary<Guid, string> people;
        if (run.Access.CanReadNames)
        {
            var nameIds = arrests.Values.Select(a => a.NameId).OfType<Guid>().Distinct().ToList();
            var names = await db.Names.AsNoTracking().Where(n => nameIds.Contains(n.Id))
                .Select(n => new { n.Id, n.LastOrBusinessName, n.FirstName }).ToDictionaryAsync(n => n.Id, cancellationToken);
            people = arrests.Values.Where(a => a.NameId is { } n && names.ContainsKey(n))
                .ToDictionary(a => a.Id, a => PersonText(names[a.NameId!.Value].LastOrBusinessName, names[a.NameId!.Value].FirstName));
        }
        else
        {
            people = await db.ArrestNameSnapshots.AsNoTracking().Where(s => ids.Contains(s.ArrestId))
                .Select(s => new { s.ArrestId, s.LastOrBusinessName, s.FirstName })
                .ToDictionaryAsync(s => s.ArrestId, s => PersonText(s.LastOrBusinessName, s.FirstName), cancellationToken);
        }
        var chargeIds = facts.Select(f => f.MostSeriousChargeId).OfType<Guid>().Distinct().ToList();
        var charges = await db.Charges.AsNoTracking().IgnoreQueryFilters()
            .Where(c => chargeIds.Contains(c.Id) && c.JurisdictionId == run.JurisdictionId)
            .Select(c => new { c.Id, c.OffenseName }).ToDictionaryAsync(c => c.Id, c => c.OffenseName, cancellationToken);
        var juvenile = await FactRows.JuvenileAsync(run, ids, cancellationToken);

        return facts.Select(f => new DailyArrestRow(
                f.ArrestId, f.RecordNumber, arrests.GetValueOrDefault(f.ArrestId)?.ArrestNum ?? string.Empty, f.ArrestDate,
                f.ArrestHour is null ? null : f.ArrestedAtUtc, people.GetValueOrDefault(f.ArrestId),
                f.MostSeriousChargeId is { } c ? charges.GetValueOrDefault(c) : null,
                f.Status, juvenile.Contains(f.ArrestId)))
            .ToList();
    }

    private async Task<List<DailyCitationRow>> CitationsAsync(
        ReportRunContext run, DateOnly? date, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken)
    {
        var query = db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, run.Access);
        query = date is { } day
            ? query.Where(f => f.IssueDate == day)
            : query.Where(f => f.IssueHour != null && f.IssuedAtUtc != null && f.IssuedAtUtc >= fromUtc!.Value && f.IssuedAtUtc < toUtc!.Value);
        var facts = await FactRows.ReadAsync(query.OrderBy(f => f.IssueDate).ThenBy(f => f.IssuedAtUtc).ThenBy(f => f.RecordNumber), cancellationToken);
        if (facts.Count == 0)
            return [];

        var ids = facts.Select(f => f.CitationId).ToList();
        var citations = await db.Citations.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.CitationNum, c.Description }).ToDictionaryAsync(c => c.Id, cancellationToken);
        return facts.Select(f => new DailyCitationRow(
                f.CitationId, f.RecordNumber, citations.GetValueOrDefault(f.CitationId)?.CitationNum ?? string.Empty, f.IssueDate,
                f.IssueHour is null ? null : f.IssuedAtUtc, citations.GetValueOrDefault(f.CitationId)?.Description ?? string.Empty))
            .ToList();
    }

    private async Task<List<DailyCaseRow>> CasesAsync(ReportRunContext run, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var facts = await FactRows.ReadAsync(db.CaseFacts.AsNoTracking().WhereVisibleTo(db, run.Access)
            .Where(f => (f.OpenedDate >= from && f.OpenedDate <= to) || (f.ClosedDate != null && f.ClosedDate >= from && f.ClosedDate <= to)), cancellationToken);
        if (facts.Count == 0)
            return [];

        var incidentIds = facts.Select(f => f.IncidentId).Distinct().ToList();
        var numbers = await db.Incidents.AsNoTracking().Where(i => incidentIds.Contains(i.Id))
            .Select(i => new { i.Id, i.IncidentNum }).ToDictionaryAsync(i => i.Id, i => i.IncidentNum, cancellationToken);
        var rows = new List<DailyCaseRow>();
        foreach (var f in facts)
        {
            if (f.OpenedDate >= from && f.OpenedDate <= to)
                rows.Add(new DailyCaseRow(f.CaseId, f.IncidentRecordNumber, numbers.GetValueOrDefault(f.IncidentId), "Opened", f.OpenedDate,
                    CaseStatuses.Label(f.Status), null));
            if (f.ClosedDate is { } closed && closed >= from && closed <= to)
                rows.Add(new DailyCaseRow(f.CaseId, f.IncidentRecordNumber, numbers.GetValueOrDefault(f.IncidentId), "Closed", closed,
                    CaseStatuses.Label(f.Status), f.Disposition is null ? null : CaseDispositions.Label(f.Disposition)));
        }
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Event, StringComparer.Ordinal).ThenBy(r => r.IncidentRecordNumber).ToList();
    }

    /// <summary>The drafts the reader may open (D2): never counted as fact, counted apart as the report runs.</summary>
    private async Task<DailyDraftCounts> DraftsAsync(CancellationToken cancellationToken)
    {
        var drafts = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(i => i.Status == RecordStatus.Draft)
            .GroupBy(i => i.ReviewStatus)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return new DailyDraftCounts(
            drafts.Where(d => d.Status != ReviewStatuses.Pending).Sum(d => d.Count),
            drafts.Where(d => d.Status == ReviewStatuses.Pending).Sum(d => d.Count));
    }

    /// <summary>
    /// Each location's address, for a reader of locations only (D11); none for anyone else. On the screen without a protected person's name in
    /// a place's words (roadmap 1.12); a file replaces it itself.
    /// </summary>
    private async Task<Dictionary<Guid, string>> AddressesAsync(
        ReportRunContext run, IEnumerable<Guid?> ids, bool asRecorded, CancellationToken cancellationToken)
    {
        if (!run.Access.CanReadLocations)
            return [];
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
            return [];
        var locations = await db.Locations.AsNoTracking().Where(l => wanted.Contains(l.Id)).ToListAsync(cancellationToken);
        var words = asRecorded ? PlaceWords.AsRecorded : await ScreenPseudonyms.ForPlacesAsync(db, user, locations, cancellationToken);
        return locations
            .Select(l => (l.Id, Text: LocationAddressText.Format(l, words)))
            .Where(l => l.Text is not null)
            .ToDictionary(l => l.Id, l => l.Text!);
    }

    private async Task<Dictionary<Guid, string>> UnitNamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        return wanted.Count == 0
            ? []
            : await db.OrgUnits.AsNoTracking().Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
    }

    private static string PersonText(string last, string? first) =>
        string.IsNullOrWhiteSpace(first) ? last : $"{last}, {first}";
}
