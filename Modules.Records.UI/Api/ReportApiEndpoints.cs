using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;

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
            .WithDescription("Needs what the run needs. report names the report (standardKey), parameters are the run's, cell names the "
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
