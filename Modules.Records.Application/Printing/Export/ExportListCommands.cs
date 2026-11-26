using System.Globalization;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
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
public sealed record ExportIncidentListCommand(GetIncidentsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the arrests list (1.7). Rows for a suspect under the adult age at arrest are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
public sealed record ExportArrestListCommand(GetArrestsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the citations list (1.7). Rows for a defendant under the adult age at issue are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
public sealed record ExportCitationListCommand(GetCitationsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the master name index list (1.7). Rows for a person under the adult age today are withheld.</summary>
[RequiresPermission(Permissions.RecordsExport)]
public sealed record ExportNameListCommand(GetNamesPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports the master location index list (1.7).</summary>
[RequiresPermission(Permissions.RecordsExport)]
public sealed record ExportLocationListCommand(GetLocationsPageQuery Query) : IRequest<CsvExport>;

/// <summary>Exports one cases queue (1.7), as <see cref="GetCasesQuery"/> returns it (at most its 500 rows).</summary>
[RequiresPermission(Permissions.RecordsExport)]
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
    public ExportCaseListValidator() => RuleFor(x => x.Query).NotNull();
}

/// <summary>The columns of each list, as the list page shows them, and how its filter reads in the log.</summary>
internal static class ExportShapes
{
    private static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string OrHash(string? number, long recordNumber) => string.IsNullOrWhiteSpace(number) ? "#" + Num(recordNumber) : number;

    public static ExportShape<IncidentDto> Incidents(ExportContextHolder c) => new(
        RecordOutputs.IncidentList, "Incident", "incidents",
        ["Record", "Incident number", "Description", "Status", "Arrests", "Created"],
        i => [Num(i.RecordNumber), OrHash(i.Details.IncidentNum, i.RecordNumber), i.Details.Description, i.Status,
              i.ArrestCount.ToString(CultureInfo.InvariantCulture), c.Value.AgencyDate(i.CreatedAtUtc)],
        i => new ExportedRecord("Incident", i.Id, i.RecordNumber));

    public static ExportShape<ArrestDto> Arrests(ExportContextHolder c, LinkedBirthDates births) => new(
        RecordOutputs.ArrestList, "Arrest", "arrests",
        ["Record", "Arrest number", "Suspect", "Arrested", "Status"],
        a => [Num(a.RecordNumber), OrHash(a.ArrestNum, a.RecordNumber), a.SuspectName, c.Value.Date(a.ArrestedAt), a.Status],
        a => new ExportedRecord("Arrest", a.Id, a.RecordNumber),
        (a, ctx) => ctx.WasJuvenile(a.AtTimeOfName?.DateOfBirth ?? births.Of(a.NameId), a.ArrestedAt.Date),
        (rows, ct) => births.LoadAsync(rows.Where(a => a.AtTimeOfName?.DateOfBirth is null).Select(a => a.NameId), ct));

    public static ExportShape<CitationDto> Citations(ExportContextHolder c, LinkedBirthDates births) => new(
        RecordOutputs.CitationList, "Citation", "citations",
        ["Record", "Citation number", "Description", "Issue date", "Status"],
        x => [Num(x.RecordNumber), OrHash(x.CitationNum, x.RecordNumber), x.Description, c.Value.Date(x.IssueDate),
              x.IsIssued ? "Issued" : "Pending"],
        x => new ExportedRecord("Citation", x.Id, x.RecordNumber),
        (x, ctx) => ctx.WasJuvenile(x.AtTimeOfName?.DateOfBirth ?? births.Of(x.DefendantNameId), x.IssueDate.Date),
        (rows, ct) => births.LoadAsync(rows.Where(x => x.AtTimeOfName?.DateOfBirth is null).Select(x => x.DefendantNameId), ct));

    public static ExportShape<NameDto> Names(ExportContextHolder c) => new(
        RecordOutputs.NameList, "Name", "names",
        ["Record", "Type", "Last or business name", "First name", "Date of birth", "Age"],
        n => [Num(n.RecordNumber), n.NameType, n.LastOrBusinessName, n.FirstName,
              n.DateOfBirth is { } dob ? c.Value.Date(dob) : null,
              PersonAge.On(n.DateOfBirth, c.Value.TodayInAgency)?.ToString(CultureInfo.InvariantCulture)],
        n => new ExportedRecord("Name", n.Id, n.RecordNumber),
        (n, ctx) => ctx.WasJuvenile(n.DateOfBirth, ctx.TodayInAgency));

    public static ExportShape<LocationDto> Locations() => new(
        RecordOutputs.LocationList, "Location", "locations",
        ["Record", "Address", "City", "ZIP", "Common place"],
        l => [Num(l.RecordNumber), LocationAddressFormatter.StreetLine(l), l.City, l.Zip, l.CommonPlaceName],
        l => new ExportedRecord("Location", l.Id, l.RecordNumber));

    public static ExportShape<CaseListItemDto> Cases(ExportContextHolder c) => new(
        RecordOutputs.CaseList, "Case", "cases",
        ["Incident record", "Incident number", "Summary", "Status", "Disposition", "Investigator", "Unit",
         "Opened", "Age (days)", "Days in status", "Last activity"],
        k => [Num(k.IncidentRecordNumber), OrHash(k.IncidentNum, k.IncidentRecordNumber), k.IncidentSummary,
              CaseStatuses.Label(k.Status), k.Disposition is null ? null : CaseDispositions.Label(k.Disposition),
              k.PrimaryInvestigatorName ?? "Unassigned", k.AssignedUnitName, c.Value.AgencyDate(k.OpenedAtUtc),
              k.AgeDays.ToString(CultureInfo.InvariantCulture), k.DaysInStatus.ToString(CultureInfo.InvariantCulture),
              k.LastActivityAtUtc is { } last ? c.Value.AgencyDate(last) : null],
        k => new ExportedRecord("Case", k.Id, k.IncidentRecordNumber));

    // ---- Filters in words. Never an identifier's value. ----

    public static string Describe(params (string Label, object? Value)[] parts)
    {
        var said = parts
            .Where(p => p.Value is not null && (p.Value is not string s || !string.IsNullOrWhiteSpace(s)))
            .Select(p => p.Value switch
            {
                DateTime d => $"{p.Label} {d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
                bool b => b ? p.Label : $"not {p.Label}",
                _ => $"{p.Label} \"{p.Value}\"",
            })
            .ToList();
        return said.Count == 0 ? "all" : string.Join("; ", said);
    }

    public static string Sort(string field, bool descending) => $"sorted by {field}{(descending ? " descending" : "")}";
}

/// <summary>
/// The date of birth of the linked master name, for a row whose snapshot of the person at the time has none (an
/// arrest or citation entered before snapshots, or by an import). The same person, so the same age test; an
/// unlinked row stays unknown and is not withheld. One query for the whole file.
/// </summary>
internal sealed class LinkedBirthDates(IApplicationDbContext db)
{
    private Dictionary<Guid, DateTime?> _births = [];

    public async Task LoadAsync(IEnumerable<Guid?> nameIds, CancellationToken cancellationToken)
    {
        var ids = nameIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return;
        _births = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToDictionaryAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.NameReadModels)
                .Where(n => ids.Contains(n.Id))
                .Select(n => new { n.Id, n.DateOfBirth }),
            n => n.Id, n => n.DateOfBirth, cancellationToken);
    }

    public DateTime? Of(Guid? nameId) => nameId is { } id && _births.TryGetValue(id, out var dob) ? dob : null;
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

        return await Exporter.ExportAsync(ExportShapes.Incidents(Context),
            async (s, page, ct) => (await s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct)).Page,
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

        return await Exporter.ExportAsync(ExportShapes.Arrests(Context, new LinkedBirthDates(Db)),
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
            ("description contains", q.DescriptionContains), ("issued from", q.IssuedFrom), ("issued to", q.IssuedTo),
            ("issued", q.IsIssued), ("needing correction", q.NeedsCorrection ? true : null))
            + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Citations(Context, new LinkedBirthDates(Db)),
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
        var description = ExportShapes.Describe(
            ("type", c?.NameType), ("name contains", c?.NameContains), ("born from", c?.DateOfBirthFrom),
            ("born to", c?.DateOfBirthTo), ("sex", c?.SexId), ("race", c?.RaceId),
            ("height from", c?.HeightInchesMin), ("height to", c?.HeightInchesMax),
            ("weight from", c?.WeightLbsMin), ("weight to", c?.WeightLbsMax),
            ("hair", c?.HairColorId), ("eyes", c?.EyeColorId),
            ("driver licence search", string.IsNullOrWhiteSpace(c?.DriversLicenseNumber) ? null : true))
            + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Names(Context),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            description, cancellationToken);
    }
}

public sealed class ExportLocationListHandler(ISender sender, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones)
    : ExportListHandlerBase(sender, db, tenant, timeZones), IRequestHandler<ExportLocationListCommand, CsvExport>
{
    public async Task<CsvExport> Handle(ExportLocationListCommand request, CancellationToken cancellationToken)
    {
        var q = request.Query;
        var description = ExportShapes.Describe(
            ("address contains", q.AddressContains), ("city", q.City), ("state", q.StateId), ("ZIP", q.Zip),
            ("common place", q.CommonPlaceName)) + "; " + ExportShapes.Sort(q.SortField, q.SortDescending);

        return await Exporter.ExportAsync(ExportShapes.Locations(),
            (s, page, ct) => s.Send(q with { PageNumber = page, PageSize = ListPaging.MaxPageSize }, ct),
            description, cancellationToken);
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
        await PrepareAsync(cancellationToken);
        var q = request.Query;
        var rows = await _sender.Send(q, cancellationToken);
        var description = ExportShapes.Describe(
            ("queue", q.Queue.ToString()), ("investigator", q.InvestigatorUserId), ("search", q.Search));
        IReadOnlyList<string>? notes = rows.Count >= CaseQueryLimit
            ? [$"The cases list shows at most {CaseQueryLimit} cases; this export holds the same {CaseQueryLimit}. Narrow the queue or search to see the rest."]
            : null;

        return await Exporter.ExportAllAsync(ExportShapes.Cases(Context), rows, description, cancellationToken, notes);
    }
}
