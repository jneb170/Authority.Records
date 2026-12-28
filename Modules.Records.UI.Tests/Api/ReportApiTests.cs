using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Reports and the analytics page over HTTP (roadmap 1.21 PR 4) against the real host: the catalog, a standard report's
/// run and drill-down, daily activity, and the analytics tiles and map, with their refusals (401, 403 naming the
/// permission, 400 without the antiforgery token or for a choice the report does not offer, 422 over the limits, 503
/// before the figures are built) and the audit rows a run and a drill-down write. Each test uses an agency of its own;
/// the figures themselves are counted by hand in <c>StandardReportTests</c>.
/// </summary>
public sealed class ReportApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly object ThisYear = new { relative = "YearToDate", comparison = "Both" };

    [Fact]
    public async Task A_report_runs_drills_down_and_is_audited_as_a_report_naming_no_record()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var incident = await CreateCompleteIncidentAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incident}/open"));
        await host.BuildReportFactsAsync();

        var result = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/standard/offenses-by-period-and-area/run",
            new { relative = "YearToDate", columns = "none" }));
        Assert.Equal("offenses-by-period-and-area", result.GetProperty("metadata").GetProperty("definitionKey").GetString());
        Assert.Contains("Counts include only the records you may open.",
            result.GetProperty("metadata").GetProperty("captions").EnumerateArray().Select(c => c.GetString()));

        var audit = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "RunStandardReportQuery");
        Assert.Equal(AuditOutcomes.Succeeded, audit.Outcome);
        Assert.Equal(AuditKind.Report.ToString(), audit.Category);
        Assert.Empty(await NamedAsync(audit));

        var drill = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/cell-rows", new
        {
            report = new { standardKey = "offenses-by-period-and-area" },
            parameters = new { relative = "YearToDate", columns = "none" },
            cell = new { measure = "offenses" },
        }));
        Assert.Equal(0, drill.GetProperty("totalCount").GetInt32());
        Assert.Equal("Offenses", drill.GetProperty("measureTitle").GetString());
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetReportCellRowsQuery" && r.Category == AuditKind.List.ToString());

        // Opening the report put its case in the queue (the default intake): the workload counts it, and the drill-down's
        // audit row names exactly the cases it listed.
        var workload = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/standard/case-workload/run", new { relative = "Last7Days" }));
        var open = workload.GetProperty("total").GetProperty("cells").EnumerateArray()
            .Single(c => c.GetProperty("column").GetString() == "total").GetProperty("value").GetDecimal();
        Assert.True(open >= 1);
        var cases = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/cell-rows", new
        {
            report = new { standardKey = "case-workload" },
            parameters = new { relative = "Last7Days" },
            cell = new { measure = "cases.open" },
        }));
        Assert.Equal(open, cases.GetProperty("totalCount").GetInt32());
        var listed = cases.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("recordId").GetGuid()).ToList();
        var caseRow = (await host.AuditRowsForAsync(account.UserId))
            .Where(r => r.RequestName == "GetReportCellRowsQuery").OrderBy(r => r.OccurredOnUtc).Last();
        Assert.Equal(listed.Order(), (await NamedAsync(caseRow)).Select(s => s.Id).Order());
        Assert.All(await NamedAsync(caseRow), s => Assert.Equal("Case", s.Type));

        // A cell the result does not have is not found.
        var missing = await supervisor.PostAsync("/api/v1/reports/cell-rows", new
        {
            report = new { standardKey = "offenses-by-period-and-area" },
            parameters = new { relative = "YearToDate" },
            cell = new { measure = "arrests" },
        });
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(missing, HttpStatusCode.NotFound)));

        var summary = await JsonAsync(await supervisor.GetAsync("/api/v1/analytics/summary?period=YearToDate"));
        var entered = summary.GetProperty("tiles").EnumerateArray().Single(t => t.GetProperty("key").GetString() == "incidents-entered");
        Assert.True(entered.GetProperty("value").GetDecimal() >= 1);

        var map = await JsonAsync(await supervisor.GetAsync("/api/v1/analytics/map?window=Last28Days"));
        Assert.Equal("Last28Days", map.GetProperty("window").GetString());

        // The hot-spot layer (roadmap 2.8): squares and their counts, no record; audited as a Report that names none.
        var hot = await JsonAsync(await supervisor.GetAsync("/api/v1/analytics/hot-spots"));
        Assert.Equal(JsonValueKind.Array, hot.GetProperty("cells").ValueKind);
        Assert.Equal(250, hot.GetProperty("cellMeters").GetInt32());
        Assert.Equal(28, hot.GetProperty("windowDays").GetInt32());
        Assert.Equal(5, hot.GetProperty("minimumCount").GetInt32());
        Assert.Contains("over the last 28 days", hot.GetProperty("howCounted").GetString());
        Assert.DoesNotContain("recordId", hot.GetRawText());
        Assert.False(hot.GetProperty("includesArrests").GetBoolean());
        Assert.DoesNotContain("police-initiated", hot.GetProperty("howCounted").GetString());
        var withArrests = await JsonAsync(await supervisor.GetAsync("/api/v1/analytics/hot-spots?includeArrests=true&includeCitations=true"));
        Assert.True(withArrests.GetProperty("includesArrests").GetBoolean());
        Assert.True(withArrests.GetProperty("includesCitations").GetBoolean());
        Assert.Contains("police-initiated", withArrests.GetProperty("howCounted").GetString());
        var hotRow = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "GetAnalyticsHotSpotsQuery").OrderBy(r => r.OccurredOnUtc).First();
        Assert.Equal(AuditKind.Report.ToString(), hotRow.Category);
        Assert.Equal(AuditOutcomes.Succeeded, hotRow.Outcome);
        Assert.Empty(await NamedAsync(hotRow));
        // The row keeps the request's choices, so a read with arrests and citations is told from one without.
        var hotRows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "GetAnalyticsHotSpotsQuery").OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(2, hotRows.Count);
        Assert.NotEqual(hotRows[0].Payload, hotRows[1].Payload);

        var daily = await JsonAsync(await supervisor.GetAsync($"/api/v1/reports/daily-activity?date={DateTime.UtcNow:yyyy-MM-dd}"));
        Assert.Equal(JsonValueKind.Array, daily.GetProperty("incidents").ValueKind);
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetDailyActivityQuery");
    }

    [Fact]
    public async Task Before_the_figures_are_first_built_a_report_answers_503()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var response = await supervisor.PostAsync("/api/v1/reports/standard/arrests-by-charge/run", ThisYear);
        Assert.Equal("report-facts-building", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.ServiceUnavailable)));
        var summary = await supervisor.GetAsync("/api/v1/analytics/summary");
        Assert.Equal("report-facts-building", Problem.Code(await Problem.ReadAsync(summary, HttpStatusCode.ServiceUnavailable)));
    }

    [Fact]
    public async Task A_switched_off_module_takes_its_report_away_and_a_run_names_the_module()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        await host.BuildReportFactsAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Cases}", new { enabled = false, expectedVersion = 0 })).StatusCode);

        // The agency's choice, not the reader's permissions: the report leaves the catalog, and a run is refused naming the module.
        var catalog = await JsonAsync(await supervisor.GetAsync("/api/v1/reports/catalog"));
        var keys = catalog.GetProperty("standard").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToList();
        Assert.DoesNotContain("case-workload", keys);
        Assert.Contains("offenses-by-period-and-area", keys);
        var refused = await supervisor.PostAsync("/api/v1/reports/standard/case-workload/run", ThisYear);
        Assert.Equal(ApiProblems.ModuleSwitchedOffCode, Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        // The other reports still run.
        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostAsync("/api/v1/reports/standard/offenses-by-period-and-area/run", ThisYear)).StatusCode);
    }

    [Fact]
    public async Task A_report_that_needs_a_permission_the_reader_lacks_names_it()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await host.BuildReportFactsAsync();

        var response = await officer.PostAsync("/api/v1/reports/standard/citations-by-officer/run", ThisYear);
        var problem = await Problem.ReadAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(problem));
        Assert.Equal(Permissions.ReportsOfficer, problem.GetProperty("permission").GetString());

        var catalog = await JsonAsync(await officer.GetAsync("/api/v1/reports/catalog"));
        var keys = catalog.GetProperty("standard").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToList();
        Assert.Contains("offenses-by-period-and-area", keys);
        Assert.Contains("daily-activity", keys);
        Assert.DoesNotContain("citations-by-officer", keys);

        // A dispatcher holds no reports.run.
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await dispatcher.GetAsync("/api/v1/reports/catalog"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await dispatcher.GetAsync("/api/v1/analytics/hot-spots"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await host.BuildReportFactsAsync();

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/reports/catalog")).StatusCode);

        var withoutToken = await supervisor.SendAsync(HttpMethod.Post, "/api/v1/reports/standard/clearance/run", ThisYear, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));

        var badChoice = await supervisor.PostAsync("/api/v1/reports/standard/clearance/run", new { relative = "YearToDate", rows = "officer" });
        var validation = await Problem.ReadAsync(badChoice, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(validation));
        Assert.True(validation.GetProperty("errors").TryGetProperty("Parameters.Rows", out _));

        var unknown = await supervisor.PostAsync("/api/v1/reports/standard/no-such-report/run", ThisYear);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(unknown, HttpStatusCode.BadRequest)));

        var tooLarge = await supervisor.PostAsync("/api/v1/reports/standard/offenses-by-period-and-area/run",
            new { from = "2017-01-01", to = "2026-12-31", grouping = "Day", rows = "category" });
        Assert.Equal("report-too-large", Problem.Code(await Problem.ReadAsync(tooLarge, HttpStatusCode.UnprocessableEntity)));

        var badWindow = await supervisor.GetAsync("/api/v1/reports/daily-activity?from=2026-11-30T22:00Z&to=2026-12-01T06:00");
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(badWindow, HttpStatusCode.BadRequest)));
        var longWindow = await supervisor.GetAsync("/api/v1/reports/daily-activity?from=2026-11-30T06:00&to=2026-12-01T07:00");
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(longWindow, HttpStatusCode.BadRequest)));
        await JsonAsync(await supervisor.GetAsync("/api/v1/reports/daily-activity?from=2026-11-30T22:00&to=2026-12-01T06:00"));
        // 2:30 on the second Sunday of March does not exist in Central time: refused, never a server error.
        var skipped = await supervisor.GetAsync("/api/v1/reports/daily-activity?from=2027-03-14T02:30&to=2027-03-14T10:00");
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(skipped, HttpStatusCode.BadRequest)));
        var nullAreas = await supervisor.PostAsync("/api/v1/reports/standard/clearance/run", new { relative = "YearToDate", areas = (string[]?)null });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(nullAreas, HttpStatusCode.BadRequest)));
    }

    /// <summary>Roadmap 1.12, D24: the agency's layers are choices of the catalog, and a run takes one for its rows and to filter by.</summary>
    [Fact]
    public async Task A_report_runs_by_a_layer_of_the_agencys_and_refuses_one_that_is_not()
    {
        var agency = await NewAgencyAsync();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var layer = (await JsonAsync(await admin.PostAsync("/api/v1/area-layers", new { kind = "Beat", name = "Patrol beats" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        const string lines = "StreetName,FromNumber,ToNumber,Side,Zip,AreaCode\nMain,1,99,Both,75074,11\n";
        var file = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(lines)), "file", "beats.csv" },
            { new StringContent("AddressRanges"), "format" }, { new StringContent("2026-01-01"), "effectiveOn" },
        };
        var versions = $"/api/v1/area-layers/{layer}/versions";
        var draft = (await JsonAsync(await admin.PostAsync(versions, file))).GetProperty("version").GetProperty("id").GetGuid();
        Assert.True((await admin.PostAsync($"{versions}/{draft}/activate")).IsSuccessStatusCode);
        await host.BuildReportFactsAsync();

        const string run = "/api/v1/reports/standard/offenses-by-period-and-area/run";
        var offered = (await JsonAsync(await supervisor.GetAsync("/api/v1/reports/catalog"))).GetProperty("standard").EnumerateArray()
            .Single(r => r.GetProperty("key").GetString() == "offenses-by-period-and-area");
        Assert.Equal(layer, Assert.Single(offered.GetProperty("areaLayers").EnumerateArray()).GetProperty("id").GetGuid());
        var rows = offered.GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("label").GetString() == "Patrol beats").GetProperty("key").GetString();

        await JsonAsync(await supervisor.PostAsync(run, new { relative = "YearToDate", columns = rows }));
        await JsonAsync(await supervisor.PostAsync(run, new { relative = "YearToDate", areaLayerId = layer, areas = new[] { "11" } }));
        foreach (var (body, field) in new (object, string)[]
                 {
                     (new { relative = "YearToDate", areaLayerId = layer, areas = new[] { "12" } }, "Parameters.Areas"),
                     (new { relative = "YearToDate", areaLayerId = layer }, "Parameters.Areas"),
                     (new { relative = "YearToDate", areaLayerId = Guid.NewGuid(), areas = new[] { "11" } }, "Parameters.AreaLayerId"),
                     (new { relative = "YearToDate", columns = $"layer:{Guid.NewGuid():N}" }, "Parameters.Columns"),
                 })
        {
            var problem = await Problem.ReadAsync(await supervisor.PostAsync(run, body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"{field}: {problem}");
        }
    }

    [Fact]
    public async Task A_report_prints_and_exports_through_the_output_log_and_each_file_is_audited_as_an_export()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var incident = await CreateCompleteIncidentAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incident}/open"));
        await host.BuildReportFactsAsync();

        // A standard report's figures as a PDF (1.21, D32): a file, logged as figures (its output row, written with the
        // file, says it was prepared; the access row confirms it was handed over), the access row naming no record.
        var pdf = await supervisor.PostAsync("/api/v1/reports/export", new
        {
            report = new { standardKey = "offenses-by-period-and-area" },
            format = "pdf",
            parameters = new { relative = "YearToDate", comparison = "Both" },
        });
        var bytes = await FileAsync(pdf, "application/pdf");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.StartsWith("offenses-by-period-and-area-P-", pdf.Content.Headers.ContentDisposition?.FileNameStar ?? pdf.Content.Headers.ContentDisposition?.FileName);
        var rows = await host.AuditRowsForAsync(account.UserId);
        var printed = Assert.Single(rows, r => r.RequestName == "ExportReportResultCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Export.ToString()), (printed.Outcome, printed.Category));
        Assert.Empty(await NamedAsync(printed));
        Assert.Contains(rows, r => r.Message.StartsWith("Report result export prepared (PDF, ", StringComparison.Ordinal)
            && r.Message.Contains("of figures, naming no record; Offenses by period and area v1;", StringComparison.Ordinal));

        // The daily activity report for a shift as a CSV: the incident opened just now is on it, and its access row names it.
        var zone = AgencyTimeZone.FromConfigValue(null);
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        var from = now.AddHours(-23);
        var csv = await supervisor.PostAsync("/api/v1/reports/export", new
        {
            report = new { standardKey = "daily-activity" },
            format = "csv",
            from = from.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
            to = from.AddHours(24).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
        });
        var text = Encoding.UTF8.GetString(await FileAsync(csv, "text/csv"));
        Assert.Contains("\r\nIncident,", text);
        Assert.Contains("Counts include only the records you may open.", text);
        var exported = (await host.AuditRowsForAsync(account.UserId))
            .Where(r => r.RequestName == "ExportReportResultCommand").OrderBy(r => r.OccurredOnUtc).Last();
        Assert.Contains((await NamedAsync(exported)), s => s.Type == "Incident" && s.Id == incident);
    }

    [Fact]
    public async Task A_report_file_is_refused_without_its_permission_its_token_or_a_window_on_the_agencys_clock()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await host.BuildReportFactsAsync();
        var figures = new
        {
            report = new { standardKey = "offenses-by-period-and-area" },
            format = "Csv",
            parameters = new { relative = "YearToDate" },
        };

        // An officer prints but does not export records in bulk: the CSV names the permission it needs.
        var refused = await Problem.ReadAsync(await officer.PostAsync("/api/v1/reports/export", figures), HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(refused));
        Assert.Equal(Permissions.RecordsExport, refused.GetProperty("permission").GetString());

        var withoutToken = await supervisor.SendAsync(HttpMethod.Post, "/api/v1/reports/export", figures, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));

        // Every refusal of a window names the body's own field, whichever check refuses it.
        async Task<string[]> RefusedFieldsAsync(object body)
        {
            var problem = await Problem.ReadAsync(await supervisor.PostAsync("/api/v1/reports/export", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            return problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray();
        }
        var daily = new { standardKey = "daily-activity" };
        Assert.Equal(["From"], await RefusedFieldsAsync(new { report = daily, format = "pdf", from = "2026-11-30T22:00Z", to = "2026-12-01T06:00" }));
        Assert.Equal(["To"], await RefusedFieldsAsync(new { report = daily, format = "pdf", from = "2026-11-30T06:00", to = "2026-12-01T07:00" }));
        Assert.Equal(["Date"], await RefusedFieldsAsync(new { report = daily, format = "pdf", date = "2026-11-30", from = "2026-11-30T06:00", to = "2026-11-30T07:00" }));
        Assert.Equal(["Parameters"], await RefusedFieldsAsync(new { report = daily, format = "pdf", date = "2026-11-30", parameters = new { relative = "YearToDate" } }));
        Assert.Equal(["Date"], await RefusedFieldsAsync(new { report = figures.report, format = "pdf", parameters = figures.parameters, date = "2026-11-30" }));
        // A format left out is refused, never taken for a CSV.
        var noFormat = await supervisor.PostAsync("/api/v1/reports/export", new { report = figures.report, parameters = figures.parameters });
        Assert.Equal(HttpStatusCode.BadRequest, noFormat.StatusCode);
    }

    private static async Task<byte[]> FileAsync(HttpResponseMessage response, string mediaType)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
        return await response.Content.ReadAsByteArrayAsync();
    }

    [Fact]
    public async Task The_routes_are_in_the_openapi_document()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, await NewAgencyAsync()));
        var document = await JsonAsync(await supervisor.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/v1/reports/catalog", "/api/v1/reports/standard/{key}/run", "/api/v1/reports/cell-rows",
                     "/api/v1/reports/daily-activity", "/api/v1/analytics/summary", "/api/v1/analytics/map", "/api/v1/analytics/hot-spots",
                     "/api/v1/reports/export",
                 })
            Assert.True(paths.TryGetProperty(path, out _), path);

        // A daily activity window's ends are times on the agency's clock, not RFC 3339 instants a client would move into
        // its own zone.
        var schemas = document.GetProperty("components").GetProperty("schemas");
        foreach (var field in new[] { "from", "to" })
        {
            var schema = schemas.GetProperty("DailyActivityDto").GetProperty("properties").GetProperty(field);
            Assert.False(schema.TryGetProperty("format", out _), schema.GetRawText());
            Assert.True(schema.TryGetProperty("pattern", out _), schema.GetRawText());
            Assert.Contains("agency's time zone", schema.GetProperty("description").GetString());
        }
        Assert.True(schemas.GetProperty("AnalyticsMapDto").GetProperty("properties").TryGetProperty("refreshing", out _));
    }

    /// <summary>The records an audit row names: one lives on the row itself, several in its subjects table.</summary>
    private async Task<List<(string Type, Guid Id)>> NamedAsync(Modules.Records.Application.ReadModels.AuditLogReadModel row)
    {
        var listed = await host.AuditSubjectsAsync(row.Id);
        if (listed.Count > 0)
            return listed.Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        return row.AggregateId == Guid.Empty ? [] : [(row.RecordType, row.AggregateId)];
    }

    private async Task<Guid> NewAgencyAsync()
    {
        // Reports open without review, so a test can open one directly.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
