using System.Globalization;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Saved;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// Reports and the analytics page over HTTP (roadmap 1.21, PR 4, <c>Documents/specs/1.21-reports.md</c>, "API Changes"):
/// the catalog, a standard report's run, a cell's drill-down, the daily activity report, and the analytics tiles and map.
/// Each endpoint sends one MediatR request and decides nothing: counts follow the reader's visibility (D10), a record type
/// they cannot read is withheld rather than shown as zero (D11), and every run is audited (D30, D31).
/// </summary>
/// <remarks>
/// <para><b>Errors.</b> <c>report-facts-building</c> (503) until the agency's report facts are first built;
/// <c>report-needs-permission</c> (403, naming <c>permission</c>) for a report or a choice that needs a permission the
/// reader lacks; <c>report-too-large</c> (422) over the fixed limits; a cell the result does not have is a 404.</para>
/// <para><b>Runs are POSTs</b> with the antiforgery token: their parameters are a body, and each run writes an audit
/// row.</para>
/// <para>The request bodies live here, not in <c>ApiContracts.cs</c>, so this item does not edit the API track's shared
/// contracts file.</para>
/// </remarks>
public static class ReportApiEndpoints
{
    public static RouteGroupBuilder MapReportApi(this RouteGroupBuilder api)
    {
        var reports = api.MapGroup("/reports").WithTags("Reports");

        reports.MapGet("/catalog", (ISender sender, CancellationToken ct) => sender.Send(new GetReportCatalogQuery(), ct))
            .Produces<ReportCatalogDto>()
            .WithSummary("The standard reports you may run, with their choices, and how each measure counts")
            .WithDescription("Needs reports.run. A report whose records you cannot read is not listed, and a choice that needs a permission "
                + "you lack (an area needs location.read, investigators reports.officer, the juvenile split restricted.juvenile) is left "
                + "out. The first choice of each list is the report's default. route says how a report runs: standard through "
                + "POST /reports/standard/{key}/run, daily-activity through GET /reports/daily-activity.");

        reports.MapPost("/standard/{key}/run", (string key, [FromBody] ReportParameters parameters, ISender sender, CancellationToken ct) =>
                sender.Send(new RunStandardReportQuery(key, parameters), ct))
            .Produces<ReportResult>()
            .WithSummary("Run a standard report")
            .WithDescription("Needs reports.run and the report's reads (offenses and clearance: incident.read; arrests by charge: arrest.read; "
                + "citations by officer: citation.read and reports.officer; case workload: case.read). The body is the period (from and to, "
                + "agency-local dates both included, or relative), the comparison, and the report's choices of rows, columns, measure, "
                + "split, date basis and grouping, and its filters (areas, owningUnitIds with the units beneath them, codes). Counts include "
                + "only the records you may open. A part you may not see is left out of measures and named in metadata.notIncluded, never "
                + "shown as 0. A rate is a fraction (0.25 is 25%) and null when its denominator is 0; a median is null when nothing was "
                + "counted. percentChange is null when the earlier count is under 10. Audited as a "
                + "Report naming no record. 503 report-facts-building until the agency's figures are first built; 422 report-too-large "
                + "over 5,000 figures, 100,000 rows or 30 seconds.");

        reports.MapPost("/cell-rows", (ReportCellRowsRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToQuery(), ct))
            .Produces<ReportCellRows>()
            .WithSummary("The rows a report's cell counted (drill-down)")
            .WithDescription("Needs what the run needs. report names the report: a standardKey, a savedReportId, or a custom report's "
                + "definition (whose parameters take only the period and the comparison). parameters are the run's, cell names the "
                + "measure, the row (null for the total row), the column (null or total for every column), which figure (Current, "
                + "PriorPeriod or SamePeriodLastYear) and, for a rate, the part (Numerator or Denominator). The rows' total is the "
                + "cell's: one per offense, victim, charge or record, or for a distinct count one per unit, naming its first record. "
                + $"pageSize is at most {ListPaging.MaxPageSize}. refreshing is true while the figures are being refreshed. Audited as a "
                + "List naming the records on the page. A cell the result does not have is a 404.");

        reports.MapGet("/daily-activity", async ([AsParameters] DailyActivityParameters parameters, ISender sender, CancellationToken ct) =>
                parameters.ToQuery(out var refused) is { } query
                    ? Results.Ok(await sender.Send(query, ct))
                    : refused!)
            .Produces<DailyActivityDto>()
            .WithSummary("The daily activity report: a day's or a shift's incidents approved, arrests, citations and cases")
            .WithDescription("Needs reports.run, and each section its type's read (a section you cannot read is null and named in "
                + "notIncluded). date is an agency-local date (yesterday when neither date nor a window is given); from and to are a "
                + "window of up to 24 hours as wall-clock times in the agency's zone (2026-11-30T22:00), to not included. Incidents are "
                + "those that first left Draft in it. An arrest or citation with no time entered is listed on its date but in no window, "
                + "and a time not entered is null. drafts counts the drafts waiting now. refreshing is true while the figures are being "
                + "refreshed. Audited as a List naming every record shown.");

        MapBuilder(reports);

        var analytics = api.MapGroup("/analytics").WithTags("Reports");

        analytics.MapGet("/summary", (ReportRelativePeriod? period, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAnalyticsSummaryQuery(period ?? ReportRelativePeriod.Last7Days), ct))
            .Produces<AnalyticsSummaryDto>()
            .WithSummary("The analytics page's tiles, with comparisons")
            .WithDescription("Needs reports.run. period is Last7Days (the default), Last28Days, MonthToDate or YearToDate. Each tile counts one "
                + "measure, with the prior period and the same period last year (none for a figure at the time of the request), and "
                + "names the standard report that counts it the same way where you may run one. A tile for a record type you cannot read "
                + "is absent and named in metadata.notIncluded. Audited as a Report.");

        analytics.MapGet("/map", (AnalyticsMapWindow? window, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAnalyticsMapQuery(window ?? AnalyticsMapWindow.Last7Days), ct))
            .Produces<AnalyticsMapDto>()
            .WithSummary("The analytics page's activity map: the reportable incidents, arrests and citations you may open, by location")
            .WithDescription("Needs reports.run and location.read. window is Last24Hours (by each record's time; one with no time entered is "
                + "left out), Last7Days (the default), Last28Days or Last90Days (by each record's own date). Drafts and voided records are "
                + "never mapped. from and to are the agency days the window covers. refreshing is true while the figures are being refreshed. "
                + "Audited as a List naming every record mapped.");

        analytics.MapGet("/hot-spots", (bool? includeArrests, bool? includeCitations, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAnalyticsHotSpotsQuery(includeArrests ?? false, includeCitations ?? false), ct))
            .Produces<AnalyticsHotSpotsDto>()
            .WithSummary("The analytics map's hot-spot layer: counts of the records you may open, in the squares of a grid")
            .WithDescription("Needs reports.run and location.read. Counts the reportable incidents you may open, and the arrests and citations too when includeArrests "
                + "or includeCitations is true (both false by default: they are police-initiated, so they show where police were, and the "
                + "result then carries that caveat in howCounted). Drafts "
                + "and voided records are never counted, and a juvenile, sensitive, internal or sealed record you cannot open never adds to a square. "
                + "Each record is placed by its own date, over the agency's window (setting HotSpotWindowDays, ending today), in squares of the agency's size "
                + "(HotSpotCellMeters). A square is left out, and counted in cellsSuppressed, unless it holds at least HotSpotMinimumCount records (never below 3) and each kind of record in it has none or at least that many, so two reads that differ in includeArrests or includeCitations cannot be taken apart to find a kind below the minimum. "
                + "No total of the records read is returned. cells hold each shown square's edges and its count; no record, "
                + "identifier or coordinate of a record is returned. recordsWithoutCoordinates counts records in the window with no place on "
                + "the map. refreshing is true while the figures are being refreshed. Audited as a Report (no record is named).");

        return reports;
    }

    /// <summary>
    /// The report enumerations whose schema the generator writes where it first meets one, as a nullable property, so it
    /// lists <c>null</c> among the values (spec Review "PR 5", item 10). Every nullable use of these is a property that
    /// already says so (<c>oneOf</c> with <c>null</c>), and a list of them (<c>StandardReportDto.dateBases</c>) never holds
    /// one, so <c>null</c> is not one of their values and the generated TypeScript types leave it out.
    /// </summary>
    internal static readonly string[] ReportEnumSchemas =
        [nameof(ReportDateBasis), nameof(ReportPeriodGrouping), nameof(ReportRelativePeriod), nameof(ReportCellPart)];

    /// <summary>Takes <c>null</c> out of the values of <see cref="ReportEnumSchemas"/> in the OpenAPI document.</summary>
    internal static void DropNullFromReportEnums(Microsoft.OpenApi.OpenApiDocument document)
    {
        if (document.Components?.Schemas is not { } schemas)
            return;
        foreach (var name in ReportEnumSchemas)
        {
            if (schemas.TryGetValue(name, out var schema) && schema is Microsoft.OpenApi.OpenApiSchema { Enum: { } values } concrete)
            {
                concrete.Enum = [.. values.Where(v => v is not null)];
                concrete.Type &= ~Microsoft.OpenApi.JsonSchemaType.Null;
            }
        }
    }

    /// <summary>
    /// The custom report builder (roadmap 1.28, PR 7): running a definition, a saved report or a list of records, and saving,
    /// sharing and deleting reports and code groups. Each route sends one MediatR request; whoever runs a report sees only
    /// what they may see (D10, D25).
    /// </summary>
    /// <summary>The keys asked about, or null for the whole list: no <c>keys</c> in the query string is the whole list.</summary>
    private static IReadOnlyList<string>? PeopleKeys(string[]? keys) => keys is { Length: > 0 } ? keys : null;

    private static void MapBuilder(RouteGroupBuilder reports)
    {
        const string definition = "A definition is a source (incidents, offenses, victims, arrests, arrest-charges, citations, violations or "
            + "cases), up to two row dimensions, columns (period, a dimension, or none) with a grouping for period columns, one to six of "
            + "the source's measures, its dateField, filters (each a field and the values it is one of), sortBy, sortDescending and the "
            + "output (Table, BarChart, LineChart or Rows, with rowFields for Rows), every key from GET /reports/catalog's sources. ";
        const string parameters = "parameters are the period (from and to, agency-local dates both included, or relative) and the "
            + "comparison; a custom report's own choices and filters are its definition's, so rows, columns, measure, split, dateBasis, "
            + "grouping, areas, codes and owningUnitIds are refused. ";

        reports.MapPost("/run", (RunReportDefinitionRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new RunReportDefinitionQuery(request.Definition, request.Parameters), ct))
            .Produces<ReportResult>()
            .WithSummary("Run a custom report's definition (the builder's Run)")
            .WithDescription("Needs reports.run and reports.build (running a definition that is not saved is building), the source's read, "
                + "and each dimension's and filter's permission (refused as report-needs-permission, naming it). " + definition + parameters
                + "Counts include only the records you may open. Audited as a Report whose row keeps the whole definition. 503 "
                + "report-facts-building until the agency's figures are first built; 422 report-too-large over 5,000 figures, 100,000 rows "
                + "or 30 seconds. A definition whose output is Rows is read with POST /reports/rows.");

        reports.MapPost("/saved/{id:guid}/run", (Guid id, [FromBody] ReportParameters parameters, ISender sender, CancellationToken ct) =>
                sender.Send(new RunSavedReportQuery(id, parameters), ct))
            .Produces<ReportResult>()
            .WithSummary("Run a saved report")
            .WithDescription("Needs reports.run and what its definition needs, under your own permissions and visibility: a dimension or "
                + "filter you may not use is refused, naming the permission. " + parameters + "A report not shared with you, deleted, or "
                + "another agency's is a 404. Audited as a Report naming the saved report and its version.");

        reports.MapPost("/rows", (ReportRowsRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToQuery(), ct))
            .Produces<ReportRecordsPage>()
            .WithSummary("A page of a custom report's list of records (row-level output)")
            .WithDescription("Needs what the run needs. report names a saved report (savedReportId) or carries a definition whose output is "
                + "Rows; parameters are a run's. Each row names and links its record; a column that needs a permission you lack is left "
                + $"out and named in notIncluded. pageSize is at most {ListPaging.MaxPageSize}. Audited as a List naming the records on the page.");

        var people = "Needs reports.run, reports.officer and the source's reads, and for the whole list reports.build (refused as "
            + "report-needs-permission, naming the one you lack). With keys (repeat it for each value, ?keys=...&keys=..., 1 to "
            + $"{SavedReports.MaxFilterValues} of them, as a saved report's filter holds them), only those values are listed and reports.build "
            + "is not needed: a reader who runs a saved report without building sees the names its filter holds. Only the records you may "
            + "open are read, so one known only from records restricted from you is not listed. Sorted by label, never by a count; the "
            + "filter's none (Not recorded, No investigator assigned) is not listed. 503 report-facts-building until the agency's figures "
            + "are first built; 422 report-too-large past a run's 30 seconds. ";
        reports.MapGet("/officers", ([FromQuery] string[]? keys, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReportOfficersQuery(PeopleKeys(keys)), ct))
            .Produces<IReadOnlyList<ReportFilterPersonDto>>()
            .WithSummary("The officers a custom report's officer filter may choose")
            .WithDescription("The officers printed on the issued citations you may open (the citations source: citation.read). key is the "
                + "officer filter's value (name: and a name record id, or badge: and the badge), label the officer as printed on the latest "
                + "of those citations, with the badge. " + people + "Audited as a List naming each officer's name record, or for one known "
                + "only by a badge the citation the label is read from.");

        reports.MapGet("/investigators", ([FromQuery] string[]? keys, ISender sender, CancellationToken ct) =>
                sender.Send(new GetReportInvestigatorsQuery(PeopleKeys(keys)), ct))
            .Produces<IReadOnlyList<ReportFilterPersonDto>>()
            .WithSummary("The investigators a custom report's investigator filter may choose")
            .WithDescription("The investigators of the cases you may open (the cases source: incident.read and case.read). key is the "
                + "investigator filter's value (a user id), label the user's name, or A former user. " + people
                + "Audited as a List naming each investigator.");

        reports.MapGet("/saved", (ISender sender, CancellationToken ct) => sender.Send(new GetSavedReportsQuery(), ct))
            .Produces<SavedReportsDto>()
            .WithSummary("The saved reports you may run: yours, and those shared with you")
            .WithDescription("Needs reports.run. mine and sharedWithMe; others holds the agency's other reports for a holder of admin.config, "
                + "who may unshare or delete any. Each shows its owner (a user id), last change, sharing and version.");

        reports.MapPost("/saved", async (SaveReportRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<SavedReportDto>(StatusCodes.Status201Created)
            .WithSummary("Save a new custom report (also Save as: a copy of a report you may run and read whole)")
            .WithDescription("Needs reports.build and reports.run, and every permission the definition needs: you cannot save a report you "
                + "could not run. " + definition + "name is 1 to 100 characters and description at most 500; others will read both, so "
                + "name no person. The report is private until you share it. expectedVersion is not taken.");

        reports.MapGet("/saved/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetSavedReportQuery(id), ct))
            .Produces<SavedReportDto>()
            .WithSummary("A saved report's definition")
            .WithDescription("Needs reports.run, and the report shared with you (a holder of admin.config reads any of the agency's). Else 404. "
                + "A filter on a field whose permission you lack (an officer's or investigator's, without reports.officer) comes with no "
                + "values, named in notIncluded; mayChange is then false, since such a definition cannot be saved back.");

        reports.MapPut("/saved/{id:guid}", (Guid id, SaveReportRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<SavedReportDto>()
            .WithSummary("Change a saved report: its name, description and definition")
            .WithDescription("Needs reports.build; its owner only (403 for anyone else, who may Save as a copy). The body replaces the name, "
                + "description and definition, with expectedVersion, the version you read: a newer one is 409 concurrency.");

        reports.MapPut("/saved/{id:guid}/sharing", (Guid id, ShareRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new ShareReportCommand(id, request.ExpectedVersion, request.Sharing, request.UnitIds ?? []), ct))
            .Produces<SavedReportDto>()
            .WithSummary("Share a saved report: Private, with Units (their members and the units beneath them), or with the Agency")
            .WithDescription("Its owner, with reports.build; a holder of admin.config may only make it Private. unitIds are the agency's units, "
                + "for Units only. expectedVersion is the version you read.");

        reports.MapDelete("/saved/{id:guid}", async (Guid id, [FromBody] VersionRequest request, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteReportCommand(id, request.ExpectedVersion), ct);
                return Results.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a saved report")
            .WithDescription("Its owner, with reports.build, or a holder of admin.config. The body is { expectedVersion }. A deleted report no "
                + "longer lists or runs.");

        var groups = reports.MapGroup("/code-groups");

        groups.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetReportCodeGroupsQuery(), ct))
            .Produces<ReportCodeGroupsDto>()
            .WithSummary("The agency code groups you may use: yours, and those shared with you")
            .WithDescription("Needs reports.run. A code group (\"Our Part 1\") is a named list of NIBRS offense codes, or of Texas DPS offense "
                + "codes, that a custom report's code-group filter and dimension use; it never changes a standard report.");

        groups.MapPost("/", async (SaveCodeGroupRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(request.ToCommand(null), ct)))
            .Produces<ReportCodeGroupDto>(StatusCodes.Status201Created)
            .WithSummary("Save a new code group")
            .WithDescription("Needs reports.build and reports.run. kind is Nibrs or DpsOffense (a Texas agency only); codes are 1 to 150 codes of "
                + "that kind. The group is private until you share it.");

        groups.MapGet("/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetReportCodeGroupQuery(id), ct))
            .Produces<ReportCodeGroupDto>()
            .WithSummary("A code group")
            .WithDescription("Needs reports.run, and the group shared with you (a holder of admin.config reads any of the agency's). Else 404.");

        groups.MapPut("/{id:guid}", (Guid id, SaveCodeGroupRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(request.ToCommand(id), ct))
            .Produces<ReportCodeGroupDto>()
            .WithSummary("Change a code group's name and codes")
            .WithDescription("Needs reports.build; its owner only. Its kind is fixed. expectedVersion is the version you read: a newer one is 409. "
                + "A saved report that uses it counts by its new codes from its next run.");

        groups.MapPut("/{id:guid}/sharing", (Guid id, ShareRequest request, ISender sender, CancellationToken ct) =>
                sender.Send(new ShareReportCodeGroupCommand(id, request.ExpectedVersion, request.Sharing, request.UnitIds ?? []), ct))
            .Produces<ReportCodeGroupDto>()
            .WithSummary("Share a code group, as a saved report is shared");

        groups.MapDelete("/{id:guid}", async (Guid id, [FromBody] VersionRequest request, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteReportCodeGroupCommand(id, request.ExpectedVersion), ct);
                return Results.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a code group")
            .WithDescription("Its owner, with reports.build, or a holder of admin.config. The body is { expectedVersion }. A saved report that "
                + "uses it no longer runs until its owner changes it.");
    }

    /// <summary>The body of <c>POST /reports/run</c>.</summary>
    public sealed record RunReportDefinitionRequest(ReportDefinition Definition, ReportParameters Parameters);

    /// <summary>The body of <c>POST /reports/rows</c>.</summary>
    public sealed record ReportRowsRequest(ReportReference Report, ReportParameters Parameters, int? Page = null, int? PageSize = null)
    {
        public GetReportRowsQuery ToQuery() => new(Report, Parameters, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
    }

    /// <summary>
    /// The body of <c>POST</c> and <c>PUT /reports/saved</c>: the name, description and definition, replaced whole, with the
    /// version read for a change.
    /// </summary>
    public sealed record SaveReportRequest(string Name, string? Description, ReportDefinition Definition, Guid? ExpectedVersion = null)
    {
        public SaveReportCommand ToCommand(Guid? id) => new(id, id is null ? null : ExpectedVersion, Name, Description, Definition);
    }

    /// <summary>The body of <c>POST</c> and <c>PUT /reports/code-groups</c>.</summary>
    public sealed record SaveCodeGroupRequest(
        string Name, [property: JsonRequired] ReportCodeGroupKind Kind, IReadOnlyList<string> Codes, Guid? ExpectedVersion = null)
    {
        public SaveReportCodeGroupCommand ToCommand(Guid? id) => new(id, id is null ? null : ExpectedVersion, Name, Kind, Codes);
    }

    /// <summary>The body of a <c>sharing</c> route.</summary>
    public sealed record ShareRequest(Guid? ExpectedVersion, [property: JsonRequired] ReportSharing Sharing, IReadOnlyList<Guid>? UnitIds = null);

    /// <summary>The body of a delete: the version read.</summary>
    public sealed record VersionRequest(Guid? ExpectedVersion);

    /// <summary>The body of <c>POST /reports/cell-rows</c>.</summary>
    public sealed record ReportCellRowsRequest(
        ReportReference Report, ReportParameters Parameters, ReportCellReference Cell, int? Page = null, int? PageSize = null)
    {
        public GetReportCellRowsQuery ToQuery() =>
            new(Report, Parameters, Cell, Page ?? 1, PageSize ?? ListPaging.DefaultPageSize);
    }

    /// <summary>
    /// The query of <c>GET /reports/daily-activity</c>. The window's ends are wall-clock times in the agency's zone, read as
    /// written: an offset or <c>Z</c> is refused rather than moved into another zone.
    /// </summary>
    public sealed record DailyActivityParameters(DateOnly? Date, string? From, string? To)
    {
        private static readonly string[] Formats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];

        public GetDailyActivityQuery? ToQuery(out IResult? refused)
        {
            refused = null;
            if (!TryParse(From, out var from))
            {
                refused = ApiProblems.Invalid(nameof(GetDailyActivityQuery.From), "Give the window's start as a wall-clock time, such as 2026-11-30T22:00.");
                return null;
            }
            if (!TryParse(To, out var to))
            {
                refused = ApiProblems.Invalid(nameof(GetDailyActivityQuery.To), "Give the window's end as a wall-clock time, such as 2026-12-01T06:00.");
                return null;
            }
            return new GetDailyActivityQuery(Date, from, to);
        }

        private static bool TryParse(string? value, out DateTime? time)
        {
            time = null;
            if (string.IsNullOrWhiteSpace(value))
                return true;
            if (!DateTime.TryParseExact(value.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return false;
            time = parsed;
            return true;
        }
    }
}
