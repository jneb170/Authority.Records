using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.ReadModels;
using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Export;

// Each export takes the list's own page query, as the screen sends it, and runs it page by page through MediatR
// (ListExporter). The page query checks the list's read permission and applies the list's visibility rules; the
// export adds records.export, the row cap, juvenile withholding and the output log. Page number and size in the
// query are ignored. The columns are the ones the list shows, never the whole DTO: NameDto holds the SSN and
// licence number, which no export carries.

/// <summary>Exports the incidents list (1.7).</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportIncidentListCommand(GetIncidentsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the arrests list (1.7). Rows for a suspect under the adult age at arrest are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportArrestListCommand(GetArrestsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the citations list (1.7). Rows for a defendant under the adult age at issue are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportCitationListCommand(GetCitationsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the master name index list (1.7). Rows for a person under the adult age today are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportNameListCommand(GetNamesPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the master location index list (1.7).</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportLocationListCommand(GetLocationsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports one cases queue (1.7), as <see cref="GetCasesQuery"/> returns it (at most its 500 rows).</summary>
[RequiresPermission(Permissions.RecordsExport)]
[Audited(AuditKind.Export)]
public sealed record ExportCaseListCommand(GetCasesQuery Query) : IRequest<CsvExport>;

public sealed class ExportIncidentListValidator : AbstractValidator<ExportIncidentListCommand>
{
    public ExportIncidentListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportArrestListValidator : AbstractValidator<ExportArrestListCommand>
{
    public ExportArrestListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportCitationListValidator : AbstractValidator<ExportCitationListCommand>
{
    public ExportCitationListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportNameListValidator : AbstractValidator<ExportNameListCommand>
{
    public ExportNameListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportLocationListValidator : AbstractValidator<ExportLocationListCommand>
{
    public ExportLocationListValidator() => RuleFor(x => x.Query).NotNull();
}

public sealed class ExportCaseListValidator : AbstractValidator<ExportCaseListCommand>
{
    public ExportCaseListValidator()
    {
        RuleFor(x => x.Query).NotNull();
        // A queue the Cases page offers: not All (the page shows its tabs instead), nor a number that names none.
        RuleFor(x => x.Query.Queue).IsInEnum().NotEqual(Cases.Queries.GetCases.CaseQueue.All)
            .When(x => x.Query is not null).OverridePropertyName("Queue")
            .WithMessage("Choose one of the Cases page's queues.");
    }
}

/// <summary>The columns of each list, as the list page shows them, and how its filter reads in the log.</summary>
internal static class ExportShapes
{
    private static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string OrHash(string? number, long recordNumber) => string.IsNullOrWhiteSpace(number) ? "#" + Num(recordNumber) : number;

    /// <summary>
    /// The incidents list. Its Arrests column only for a reader who can read arrests (roadmap 1.3): the count is
    /// withheld from anyone else, so the file leaves the column out rather than print 0 for every row. When it
    /// occurred and when it was reported (post-MVP item 2) are each in the incident's own zone. "Created" stays the UTC
    /// date, which the list's created filter matches (the 1.7 spec).
    /// </summary>
    public static ExportShape<IncidentDto> Incidents(ExportContextHolder c, bool withArrests, ExportPseudonyms ps) => new(
        RecordOutputs.IncidentList, "Incident", "incidents",
        withArrests
            ? ["Record", "Incident number", "Description", "Status", "Occurred from", "Occurred to", "Reported on", "Arrests", "Created"]
            : ["Record", "Incident number", "Description", "Status", "Occurred from", "Occurred to", "Reported on", "Created"],
        i => withArrests
            ? [Num(i.RecordNumber), OrHash(i.Details.IncidentNum, i.RecordNumber), ps.For(i.Id).Text(i.Details.Description), i.Status,
               .. Times(c, i), i.ArrestCount?.ToString(CultureInfo.InvariantCulture), c.Value.Date(i.CreatedAtUtc)]
            : [Num(i.RecordNumber), OrHash(i.Details.IncidentNum, i.RecordNumber), ps.For(i.Id).Text(i.Details.Description), i.Status,
               .. Times(c, i), c.Value.Date(i.CreatedAtUtc)],
        i => new ExportedRecord("Incident", i.Id, i.RecordNumber),
        BeforeWrite: (rows, ct) => ps.LoadAsync(rows.Select(i => (i.Id, i.Id)), ct));

    private static string?[] Times(ExportContextHolder c, IncidentDto i) =>
    [
        c.Value.RecordTime(i.OccurredOn, i.OccurredOnOffsetMinutes, i.OccurredOnTimeZoneId),
        c.Value.RecordTime(i.OccurredTo, i.OccurredToOffsetMinutes, i.OccurredOnTimeZoneId),
        c.Value.RecordTime(i.ReportedOn, i.ReportedOnOffsetMinutes, i.OccurredOnTimeZoneId),
    ];

    public static ExportShape<ArrestDto> Arrests(ExportContextHolder c, LinkedRecordFacts facts, ExportPseudonyms ps) => new(
        RecordOutputs.ArrestList, "Arrest", "arrests",
        ["Record", "Arrest number", "Suspect", "Arrested", "Status"],
        a => [Num(a.RecordNumber), OrHash(a.ArrestNum, a.RecordNumber),
              ps.For(a.Id).NameCell(a.NameId, a.SuspectName, a.AtTimeOfName?.DateOfBirth ?? facts.BirthOf(a.NameId)) ?? a.SuspectName,
              c.Value.Date(a.ArrestedAt), a.Status],
        a => new ExportedRecord("Arrest", a.Id, a.RecordNumber),
        // Juvenile status follows the age at the conduct, not at the arrest (Texas Family Code 51.02(2)): test the
        // arrest date, the primary incident's occurred date and the charges' offense dates, against every date of birth known.
        // An arrest restricted as a juvenile's is one whatever those say: the restriction counts every linked incident.
        (a, ctx) => facts.IsRestrictedAsJuvenile(a.Id) || ctx.WasJuvenile(
            [a.AtTimeOfName?.DateOfBirth, facts.BirthOf(a.NameId)],
            [a.ArrestedAt.Date, facts.ConductOfArrest(a.Id, ctx.Zone)]),
        async (rows, ct) =>
        {
            await facts.LoadAsync(rows.Select(a => a.NameId), [], ct, rows.Select(a => a.Id));
            await ps.LoadForArrestsAsync(rows.Select(a => a.Id), ct);
        });

    public static ExportShape<CitationDto> Citations(ExportContextHolder c, LinkedRecordFacts facts, ExportPseudonyms ps) => new(
        RecordOutputs.CitationList, "Citation", "citations",
        ["Record", "Citation number", "Description", "Issue date", "Status"],
        x => [Num(x.RecordNumber), OrHash(x.CitationNum, x.RecordNumber), ps.For(x.Id).Text(x.Description), c.Value.Date(x.IssueDate),
              x.IsIssued ? "Issued" : "Pending"],
        x => new ExportedRecord("Citation", x.Id, x.RecordNumber),
        // A citation is written at the offense, so the issue date is the conduct date.
        (x, ctx) => ctx.WasJuvenile([x.AtTimeOfName?.DateOfBirth, facts.BirthOf(x.DefendantNameId)], [x.IssueDate.Date]),
        async (rows, ct) =>
        {
            await facts.LoadAsync(rows.Select(x => x.DefendantNameId), [], ct);
            await ps.LoadForCitationsAsync(rows.Select(x => x.Id), ct);
        });

    public static ExportShape<NameDto> Names(ExportContextHolder c) => new(
        RecordOutputs.NameList, "Name", "names",
        ["Record", "Type", "Last or business name", "First name", "Date of birth", "Age"],
        n => [Num(n.RecordNumber), n.NameType, n.LastOrBusinessName, n.FirstName,
              n.DateOfBirth is { } dob ? c.Value.Date(dob) : null,
              PersonAge.On(n.DateOfBirth, c.Value.TodayInAgency)?.ToString(CultureInfo.InvariantCulture)],
        n => new ExportedRecord("Name", n.Id, n.RecordNumber),
        (n, ctx) => ctx.WasJuvenile([n.DateOfBirth], [ctx.TodayInAgency]));

    public static ExportShape<LocationDto> Locations() => new(
        RecordOutputs.LocationList, "Location", "locations",
        ["Record", "Address", "City", "ZIP", "Common place"],
        l => [Num(l.RecordNumber), LocationAddressFormatter.StreetLine(l), l.City, l.Zip, l.CommonPlaceName],
        l => new ExportedRecord("Location", l.Id, l.RecordNumber));

    public static ExportShape<CaseListItemDto> Cases(ExportContextHolder c, ExportPseudonyms ps) => new(
        RecordOutputs.CaseList, "Case", "cases",
        ["Incident record", "Incident number", "Summary", "Status", "Disposition", "Investigator", "Unit",
         "Opened", "Age (days)", "Days in status", "Last activity"],
        k => [Num(k.IncidentRecordNumber), OrHash(k.IncidentNum, k.IncidentRecordNumber),
              ps.For(k.Id).Summary(k.IncidentSummary, ps.WholeDescription(k.IncidentId), CaseReadModel.MaxSummaryLength),
              CaseStatuses.Label(k.Status), k.Disposition is null ? null : CaseDispositions.Label(k.Disposition),
              k.PrimaryInvestigatorName ?? "Unassigned", k.AssignedUnitName, c.Value.AgencyDate(k.OpenedAtUtc),
              k.AgeDays.ToString(CultureInfo.InvariantCulture), k.DaysInStatus.ToString(CultureInfo.InvariantCulture),
              k.LastActivityAtUtc is { } last ? c.Value.AgencyDate(last) : null],
        k => new ExportedRecord("Case", k.Id, k.IncidentRecordNumber),
        BeforeWrite: (rows, ct) => ps.LoadAsync(rows.Select(k => (k.Id, k.IncidentId)), ct));

    // ---- Filters in words. Never an identifier's value. ----

    public static string Describe(params (string Label, object? Value)[] parts)
    {
        var said = parts
            .Where(p => p.Value is not null && (p.Value is not string s || !string.IsNullOrWhiteSpace(s)))
            .Select(p => p.Value switch
            {
                DateTime d => $"{p.Label} {d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
                bool b => b ? p.Label : $"not {p.Label}",
                // A picklist, state or user id says nothing to an auditor and fills the column: say a filter was used.
                Guid => $"{p.Label} filter",
                int n => $"{p.Label} {n.ToString(CultureInfo.InvariantCulture)}",
                _ => $"{p.Label} \"{p.Value}\"",
            })
            .ToList();
        return said.Count == 0 ? "all" : string.Join("; ", said);
    }

    public static string Sort(string field, bool descending) => $"sorted by {field}{(descending ? " descending" : "")}";
}

/// <summary>
/// What the juvenile test needs beyond the list row, read in one query each for the whole file: the linked master
/// name's date of birth (the row's snapshot of the person may have none, or a different one), and when the conduct an
/// arrest is for happened, which can predate the arrest: the primary incident's occurred date and its charges' offense dates.
/// </summary>
/// <remarks>
/// A protective check must not get weaker because the caller can see less (the rule book's protective-check rule):
/// these facts are read through <c>ReadToDecide</c>, whatever the caller's read permissions and module switches, so an
/// exporter or printer without <c>name.read</c> or <c>incident.read</c> still has a juvenile's row withheld or marked.
/// They decide the withholding and the marking and are never put in the output. The read stays narrow: only the
/// dates, only for ids on rows the caller was already given, inside the jurisdiction (names, the shared index) and the
/// active agency (arrests and incidents), deleted records included since more known dates only make the test
/// stricter. Without an active agency nothing is read; the list queries then return no rows either, so nothing is
/// released undecided.
/// </remarks>
internal sealed class LinkedRecordFacts(IApplicationDbContext db)
{
    private Dictionary<Guid, DateTime?> _births = [];
    private Dictionary<Guid, (DateTime? On, short? Offset, string? ZoneId)> _occurred = [];
    private Dictionary<Guid, Guid?> _arrestIncidents = [];
    private IReadOnlyDictionary<Guid, DateTime> _arrestOffenses = new Dictionary<Guid, DateTime>();
    private HashSet<Guid> _juvenileArrests = [];

    /// <summary>
    /// Loads the dates for <paramref name="nameIds"/> and <paramref name="incidentIds"/>, and for each of
    /// <paramref name="arrestIds"/> its charges' and its primary incident's, found from the arrest itself: an arrest's page
    /// and list leave the primary incident out for a reader who cannot read incidents. And which of them are restricted as a
    /// juvenile's.
    /// </summary>
    public async Task LoadAsync(
        IEnumerable<Guid?> nameIds, IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken,
        IEnumerable<Guid>? arrestIds = null)
    {
        var access = db.Access;
        var arrests = (arrestIds ?? []).Distinct().ToList();
        if (arrests.Count > 0)
        {
            _arrestIncidents = await db.Arrests.AsNoTracking()
                .ReadToDecide(access)
                .Where(a => arrests.Contains(a.Id))
                .Select(a => new { a.Id, a.PrimaryIncidentId })
                .ToDictionaryAsync(a => a.Id, a => a.PrimaryIncidentId, cancellationToken);
            _arrestOffenses = await ArrestOffenseDates.EarliestAsync(db, _arrestIncidents.Keys, cancellationToken);
            _juvenileArrests = (await ArrestsHeld.JuvenileArrests(db).Where(id => arrests.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();
        }

        var names = nameIds.OfType<Guid>().Distinct().ToList();
        if (names.Count > 0)
            _births = await db.Names.AsNoTracking()
                .ReadToDecide(access)
                .Where(n => names.Contains(n.Id))
                .Select(n => new { n.Id, n.DateOfBirth })
                .ToDictionaryAsync(n => n.Id, n => n.DateOfBirth, cancellationToken);

        var incidents = incidentIds.Concat(_arrestIncidents.Values).OfType<Guid>().Distinct().ToList();
        if (incidents.Count > 0)
            _occurred = await db.Incidents.AsNoTracking()
                .ReadToDecide(access)
                .Where(i => incidents.Contains(i.Id))
                .Select(i => new { i.Id, i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId })
                .ToDictionaryAsync(i => i.Id, i => (i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId), cancellationToken);
    }

    public DateTime? BirthOf(Guid? nameId) => nameId is { } id && _births.TryGetValue(id, out var dob) ? dob : null;

    /// <summary>
    /// Whether the arrest carries the Juvenile restriction. A file or a print asks it beside the dates it has itself, because the
    /// restriction counts every incident the arrest is linked to and they count the primary one.
    /// </summary>
    public bool IsRestrictedAsJuvenile(Guid arrestId) => _juvenileArrests.Contains(arrestId);

    /// <summary>
    /// When what the arrest is for happened, as far as it is known: its primary incident's occurred date (as
    /// <see cref="OccurredOn"/> gives it) or the earliest offense date of its charges, whichever is earlier.
    /// </summary>
    public DateTime? ConductOfArrest(Guid arrestId, TimeZoneInfo agencyZone)
    {
        var occurred = _arrestIncidents.TryGetValue(arrestId, out var incidentId) ? OccurredOn(incidentId, agencyZone) : null;
        return _arrestOffenses.TryGetValue(arrestId, out var offense) && !(occurred < offense) ? offense : occurred;
    }

    /// <summary>The incident's occurred date in its own zone (else the agency's), as its page shows it.</summary>
    public DateTime? OccurredOn(Guid? incidentId, TimeZoneInfo agencyZone) =>
        incidentId is { } id && _occurred.TryGetValue(id, out var row) && row.On is { } when
            ? RecordTimes.Incident(DateTime.SpecifyKind(when, DateTimeKind.Utc), row.Offset, row.ZoneId, agencyZone).Local.Date
            : null;
}

/// <summary>
/// The victims with a pseudonym in force on the incidents an export's rows tie to (roadmap 1.19 PR 6, D26), loaded before
/// the file is written: a row's own incident, or the incidents its arrest, citation or field contact is linked to. A cell naming such a
/// victim prints the pseudonym, and a free-text cell has their names replaced (<see cref="PrintPseudonyms"/>), whatever
/// the exporter can read.
/// </summary>
internal sealed class ExportPseudonyms(IApplicationDbContext db)
{
    private PrintPseudonyms _pseudonyms = PrintPseudonyms.None;
    private IReadOnlyDictionary<Guid, List<Guid>> _incidentsOf = new Dictionary<Guid, List<Guid>>();
    private IReadOnlyDictionary<Guid, string> _wholeDescriptions = new Dictionary<Guid, string>();

    /// <summary>Reads the whole descriptions of incidents whose summaries were cut short (<see cref="PrintPseudonyms.WholeDescriptionsAsync"/>).</summary>
    public async Task LoadWholeDescriptionsAsync(
        IEnumerable<(Guid IncidentId, string? Summary)> rows, int maxLength, CancellationToken cancellationToken) =>
        _wholeDescriptions = await PrintPseudonyms.WholeDescriptionsAsync(db, rows, maxLength, cancellationToken);

    /// <summary>The incident's whole description, where <see cref="LoadWholeDescriptionsAsync"/> read it; otherwise null.</summary>
    public string? WholeDescription(Guid incidentId) => _wholeDescriptions.GetValueOrDefault(incidentId);

    /// <summary>Loads the pseudonyms for rows each tied to one incident: (the row's record, its incident).</summary>
    public async Task LoadAsync(IEnumerable<(Guid RecordId, Guid IncidentId)> rows, CancellationToken cancellationToken)
    {
        var incidentsOf = new Dictionary<Guid, List<Guid>>();
        foreach (var (recordId, incidentId) in rows)
        {
            if (!incidentsOf.TryGetValue(recordId, out var list))
                incidentsOf[recordId] = list = [];
            list.Add(incidentId);
        }
        await LoadAsync(incidentsOf, cancellationToken);
    }

    public async Task LoadForArrestsAsync(IEnumerable<Guid> arrestIds, CancellationToken cancellationToken) =>
        await LoadAsync(await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrestIds, cancellationToken), cancellationToken);

    public async Task LoadForContactsAsync(IEnumerable<Guid> contactIds, CancellationToken cancellationToken) =>
        await LoadAsync(await PrintPseudonyms.IncidentsOfContactsAsync(db, contactIds, cancellationToken), cancellationToken);

    public async Task LoadForCitationsAsync(IEnumerable<Guid> citationIds, CancellationToken cancellationToken) =>
        await LoadAsync(await PrintPseudonyms.IncidentsOfCitationsAsync(db, citationIds, cancellationToken), cancellationToken);

    private async Task LoadAsync(IReadOnlyDictionary<Guid, List<Guid>> incidentsOf, CancellationToken cancellationToken)
    {
        _incidentsOf = incidentsOf;
        _pseudonyms = await PrintPseudonyms.LoadAsync(db, incidentsOf.Values.SelectMany(x => x).Select(x => (Guid?)x), cancellationToken);
    }

    /// <summary>What a row about <paramref name="recordId"/> substitutes.</summary>
    public PseudonymSubstitution For(Guid recordId) =>
        _pseudonyms.IsEmpty || !_incidentsOf.TryGetValue(recordId, out var incidents)
            ? PseudonymSubstitution.Nothing
            : _pseudonyms.For(incidents.Select(x => (Guid?)x));
}

/// <summary>Lets a shape's cells read the export context, which is only known once the export has started.</summary>
internal sealed class ExportContextHolder
{
    public ExportContext Value { get; set; } = null!;
}

/// <summary>Shared by the six handlers: builds the exporter and the context the cells use.</summary>
public abstract class ExportListHandlerBase(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
{
    private protected IApplicationDbContext Db { get; } = db;

    private protected ListExporter Exporter { get; } = new(sender, db, tenant, timeZones);
    private protected ExportContextHolder Context { get; } = new();

    private protected async Task PrepareAsync(CancellationToken cancellationToken) =>
        Context.Value = await Exporter.ContextAsync(cancellationToken);
}

public sealed class ExportIncidentListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportIncidentListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportIncidentListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var f = q.Filter;
        var description = ExportShapes.Describe(
            ("incident number contains", f?.IncidentNumContains), ("status", f?.StatusContains),
            ("created from", f?.CreatedFrom), ("created to", f?.CreatedTo)) + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Incidents(Context, withArrests: Db.Access.CanReadArrests, new ExportPseudonyms(Db)),
            async (s, page, ct) => (await s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize, AsRecorded = true }, ct)).Page,
            description, cancellationToken);
    }
}

public sealed class ExportArrestListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportArrestListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportArrestListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var description = ExportShapes.Describe(
            ("suspect contains", q.SuspectContains), ("arrested from", q.ArrestedFrom), ("arrested to", q.ArrestedTo),
            ("status", q.StatusContains)) + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Arrests(Context, new LinkedRecordFacts(Db), new ExportPseudonyms(Db)),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            description, cancellationToken);
    }
}

public sealed class ExportCitationListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportCitationListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportCitationListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var description = ExportShapes.Describe(
            ("citation number contains", q.CitationNumber), ("description contains", q.DescriptionContains),
            ("issued from", q.IssuedFrom), ("issued to", q.IssuedTo),
            ("issued", q.IsIssued), ("needing correction", q.NeedsCorrection ? true : null))
            + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Citations(Context, new LinkedRecordFacts(Db), new ExportPseudonyms(Db)),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            description, cancellationToken);
    }
}

public sealed class ExportNameListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportNameListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportNameListCommand request, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var c = q.Criteria;
        // A licence number is an identifier: the log says a licence search was made, never which number.
        string Description(bool nameWithheld) => ExportShapes.Describe(
            // A date typed in the name (1.14, A8) is a date of birth: the name's text is quoted without it. Where the list
            // showed a victim's true name behind a pseudonym (1.14, D16), the log says a name was searched, never which.
            ("type", c?.NameType),
            ("name contains", nameWithheld ? null : NameSearchTerm.WithoutDatesOfBirth(c?.NameContains)),
            ("name search", nameWithheld && !string.IsNullOrWhiteSpace(c?.NameContains) ? true : null),
            // A date of birth is an identifier (D11): the log says the list was narrowed by one, never to which.
            ("date of birth search",
                c?.DateOfBirthFrom is null && c?.DateOfBirthTo is null && c?.NameContainsDateOfBirthToken is null ? null : true),
            ("sex", c?.SexId), ("race", c?.RaceId),
            ("height from", c?.HeightInchesMin), ("height to", c?.HeightInchesMax),
            ("weight from", c?.WeightLbsMin), ("weight to", c?.WeightLbsMax),
            ("hair", c?.HairColorId), ("eyes", c?.EyeColorId), ("license state", c?.DriversLicenseStateId),
            ("driver license search", string.IsNullOrWhiteSpace(c?.DriversLicenseNumber) ? null : true))
            + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Names(Context),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            Description(nameWithheld: false), cancellationToken, withheldFilterDescription: Description(nameWithheld: true));
    }
}

public sealed class ExportLocationListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportLocationListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportLocationListCommand request, CancellationToken cancellationToken)
    {
        var q = request.Query;
        // Where the list showed a place named for a protected person (1.12 PR 4), what was typed can be that name: the log says that an
        // address, a place's name or an area was searched, never which. A point is where someone looked, not a value to keep: only its radius.
        var layer = q.AreaLayerId is { } layerId
            ? await Db.AreaLayers.AsNoTracking().Where(l => l.Id == layerId).Select(l => l.Name).FirstOrDefaultAsync(cancellationToken) ?? "a layer not found"
            : null;
        string Description(bool nameWithheld)
        {
            (string, object?) Typed(string label, string searched, string? text) =>
                nameWithheld ? (searched, string.IsNullOrWhiteSpace(text) ? null : true) : (label, text);
            return ExportShapes.Describe(
                ("kind", q.Kind), Typed("address contains", "address search", q.AddressContains),
                ("street number from", q.StreetNumberFrom), ("street number to", q.StreetNumberTo),
                Typed("cross street", "cross street search", q.CrossStreetContains), Typed("city", "city search", q.City),
                ("state", q.StateId), Typed("ZIP", "ZIP search", q.Zip), Typed("common place", "common place search", q.CommonPlaceName),
                Typed("place name", "place name search", q.PlaceName),
                ("near a point, within meters", q.NearLatitude is null ? null : q.RadiusMeters),
                Typed("in area", "area search", layer is null ? null : $"{q.AreaCode?.Trim()} of {layer}"))
                + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);
        }

        return await Exporter.ExportAsync(ExportShapes.Locations(),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            Description(nameWithheld: false), cancellationToken, withheldFilterDescription: Description(nameWithheld: true));
    }
}

public sealed class ExportCaseListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportCaseListCommand, CsvExport>
{
    /// <summary>The most rows <see cref="GetCasesQuery"/> returns; an export that reaches it says so.</summary>
    internal const int CaseQueryLimit = GetCasesHandler.MaxRows;

    private readonly ISender _sender = sender;

    public async Task<CsvExport> Handle(ExportCaseListCommand request, CancellationToken cancellationToken)
    {
        // Refused before anything is prepared or logged, as the list itself is (roadmap 1.3): not an empty file.
        Cases.CaseCommandSupport.EnsureCanReadCases(Db.Access);
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var rows = await _sender.Send(q with { AsRecorded = true }, cancellationToken);
        // Roadmap 1.27: a summary cut inside a victim's details is substituted from the whole description.
        var pseudonyms = new ExportPseudonyms(Db);
        await pseudonyms.LoadWholeDescriptionsAsync(rows.Select(r => (r.IncidentId, (string?)r.IncidentSummary)), CaseReadModel.MaxSummaryLength, cancellationToken);
        var description = ExportShapes.Describe(
            ("queue", q.Queue.ToString()), ("investigator", q.InvestigatorUserId), ("search", q.Search));
        IReadOnlyList<string>? notes = rows.Count >= CaseQueryLimit
            ? [$"The cases list shows at most {CaseQueryLimit} cases; this export holds the same {CaseQueryLimit}. Narrow the queue or search to see the rest."]
            : null;

        return await Exporter.ExportAllAsync(ExportShapes.Cases(Context, pseudonyms), rows, description, cancellationToken, notes,
            capped: rows.Count >= CaseQueryLimit);
    }
}
