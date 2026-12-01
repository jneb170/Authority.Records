using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The custom report builder over HTTP (roadmap 1.28 PR 7) against the real host: a definition's run, a saved report's
/// save, change, sharing, run by a colleague and delete, row-level output and code groups, with the refusals the API
/// conventions set (401, 400 without the antiforgery token or for an unknown field, 403 naming the permission, 404 for
/// another agency's report, 409 for a stale version, 422 over the limits) and the audit rows they write. The figures
/// themselves are counted by hand in <c>ReportBuilderTests</c>.
/// </summary>
public sealed class ReportBuilderApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly object ThisYear = new { relative = "YearToDate" };

    private static object Definition(params object[] filters) => new
    {
        source = "offenses",
        rows = new[] { "fbi-category" },
        columns = "period",
        grouping = "Month",
        measures = new[] { "offenses", "incidents.distinct" },
        filters,
    };

    [Fact]
    public async Task A_definition_runs_and_its_audit_row_keeps_every_filter_and_names_no_record()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Analyst, agency);
        using var analyst = await host.SignedInAsync(account);
        await host.BuildReportFactsAsync();

        var result = await JsonAsync(await analyst.PostAsync("/api/v1/reports/run", new
        {
            definition = Definition(new { field = "offense-code", values = new[] { "120", "13A" } }, new { field = "attempted", values = new[] { "completed" } }),
            parameters = ThisYear,
        }));
        var metadata = result.GetProperty("metadata");
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("definitionKey").ValueKind);
        Assert.Equal("Custom report: Offenses", metadata.GetProperty("title").GetString());
        Assert.Equal(["offenses", "incidents.distinct"], result.GetProperty("measures").EnumerateArray().Select(m => m.GetProperty("key").GetString()));

        var audit = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "RunReportDefinitionQuery");
        Assert.Equal(AuditKind.Report.ToString(), audit.Category);
        Assert.Equal(AuditOutcomes.Succeeded, audit.Outcome);
        Assert.Empty(await host.AuditSubjectsAsync(audit.Id));
        // D30: the row says precisely what ran, every filter included.
        foreach (var kept in new[] { "offense-code", "\"120\"", "\"13A\"", "attempted", "completed", "fbi-category" })
            Assert.Contains(kept, audit.Payload);
    }

    [Fact]
    public async Task A_saved_report_is_saved_changed_shared_run_by_a_colleague_and_deleted()
    {
        var agency = await NewAgencyAsync();
        var ownerAccount = await host.CreateUserAsync(RoleNames.Analyst, agency);
        using var owner = await host.SignedInAsync(ownerAccount);
        var colleagueAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var colleague = await host.SignedInAsync(colleagueAccount);
        await host.BuildReportFactsAsync();

        var created = await owner.PostAsync("/api/v1/reports/saved", new { name = "Robbery by month", description = "CompStat", definition = Definition() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = await JsonAsync(created, HttpStatusCode.Created);
        var id = saved.GetProperty("id").GetGuid();
        var version = saved.GetProperty("version").GetGuid();
        Assert.True(saved.GetProperty("isMine").GetBoolean());
        Assert.Equal("Private", saved.GetProperty("sharing").GetString());
        Assert.Contains(await host.AuditRowsForAsync(ownerAccount.UserId), r => r.RecordType == "SavedReport" && r.ActionType == "Created");

        // Private: a colleague does not find it.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await colleague.GetAsync($"/api/v1/reports/saved/{id}"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await colleague.PostAsync($"/api/v1/reports/saved/{id}/run", ThisYear), HttpStatusCode.NotFound)));

        var changed = await JsonAsync(await owner.PutAsync($"/api/v1/reports/saved/{id}", new
        {
            name = "Robbery by month", description = (string?)null, definition = Definition(), expectedVersion = version,
        }));
        var stale = await owner.PutAsync($"/api/v1/reports/saved/{id}", new { name = "Stale", definition = Definition(), expectedVersion = version });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));

        var shared = await JsonAsync(await owner.PutAsync($"/api/v1/reports/saved/{id}/sharing", new
        {
            sharing = "Agency", expectedVersion = changed.GetProperty("version").GetGuid(),
        }));
        Assert.Equal("Agency", shared.GetProperty("sharing").GetString());

        var list = await JsonAsync(await colleague.GetAsync("/api/v1/reports/saved"));
        Assert.Contains(list.GetProperty("sharedWithMe").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        var run = await JsonAsync(await colleague.PostAsync($"/api/v1/reports/saved/{id}/run", ThisYear));
        Assert.Equal(id, run.GetProperty("metadata").GetProperty("savedReportId").GetGuid());
        // Every run is a Report row, the refused one while it was private included (D30).
        var runRows = (await host.AuditRowsForAsync(colleagueAccount.UserId)).Where(r => r.RequestName == "RunSavedReportQuery").ToList();
        Assert.All(runRows, r => Assert.Equal(AuditKind.Report.ToString(), r.Category));
        Assert.Contains(runRows, r => r.Outcome != AuditOutcomes.Succeeded);
        var runRow = Assert.Single(runRows, r => r.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(id.ToString(), runRow.Payload, StringComparison.OrdinalIgnoreCase);

        // The colleague may not change, share or delete it.
        var notOwner = await colleague.PutAsync($"/api/v1/reports/saved/{id}/sharing", new { sharing = "Private", expectedVersion = shared.GetProperty("version").GetGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, notOwner.StatusCode);

        var deleted = await owner.SendAsync(HttpMethod.Delete, $"/api/v1/reports/saved/{id}", new { expectedVersion = shared.GetProperty("version").GetGuid() });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await colleague.PostAsync($"/api/v1/reports/saved/{id}/run", ThisYear), HttpStatusCode.NotFound)));

        // Another agency's user never finds it, and the body says nothing of it.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, await NewAgencyAsync()));
        var foreign = await Problem.ReadAsync(await other.GetAsync($"/api/v1/reports/saved/{id}"), HttpStatusCode.NotFound);
        Assert.DoesNotContain("Robbery", foreign.GetRawText());
    }

    [Fact]
    public async Task A_list_of_records_reads_a_page_and_its_audit_row_names_the_records_on_it()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var incident = await CreateCompleteIncidentAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incident}/open"));
        await host.BuildReportFactsAsync();

        var page = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/rows", new
        {
            report = new { definition = new { source = "incidents", output = "Rows", rowFields = new[] { "status", "owning-unit" } } },
            parameters = new { relative = "YearToDate" },
            pageSize = 10,
        }));
        Assert.Equal(["status", "owning-unit"], page.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
        var listed = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("recordId").GetGuid()).ToList();
        Assert.Contains(incident, listed);
        var row = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetReportRowsQuery");
        Assert.Equal(AuditKind.List.ToString(), row.Category);
        Assert.Equal(listed.Order(), (await NamedAsync(row)).Select(s => s.Id).Order());
    }

    [Fact]
    public async Task Code_groups_are_saved_listed_shared_and_deleted()
    {
        var agency = await NewAgencyAsync();
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));

        var created = await analyst.PostAsync("/api/v1/reports/code-groups", new { name = "Our Part 1", kind = "Nibrs", codes = new[] { "09A", "120", "13a" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = await JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal(["09A", "120", "13A"], group.GetProperty("codes").EnumerateArray().Select(c => c.GetString()));
        var id = group.GetProperty("id").GetGuid();

        var shared = await JsonAsync(await analyst.PutAsync($"/api/v1/reports/code-groups/{id}/sharing", new
        {
            sharing = "Agency", expectedVersion = group.GetProperty("version").GetGuid(),
        }));
        Assert.Contains((await JsonAsync(await analyst.GetAsync("/api/v1/reports/code-groups"))).GetProperty("mine").EnumerateArray(),
            g => g.GetProperty("id").GetGuid() == id);

        var notNibrs = await analyst.PostAsync("/api/v1/reports/code-groups", new { name = "Bad", kind = "Nibrs", codes = new[] { "999" } });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(notNibrs, HttpStatusCode.BadRequest)));
        var noKind = await analyst.PostAsync("/api/v1/reports/code-groups", new { name = "No kind", codes = new[] { "120" } });
        Assert.Equal(HttpStatusCode.BadRequest, noKind.StatusCode);

        var deleted = await analyst.SendAsync(HttpMethod.Delete, $"/api/v1/reports/code-groups/{id}", new { expectedVersion = shared.GetProperty("version").GetGuid() });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await analyst.GetAsync($"/api/v1/reports/code-groups/{id}"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task Refusals_follow_the_api_conventions()
    {
        var agency = await NewAgencyAsync();
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await host.BuildReportFactsAsync();
        var run = new { definition = Definition(), parameters = ThisYear };

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/reports/saved")).StatusCode);

        var withoutToken = await analyst.SendAsync(HttpMethod.Post, "/api/v1/reports/run", run, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));

        // Running a definition that is not saved is building.
        var notBuilder = await Problem.ReadAsync(await officer.PostAsync("/api/v1/reports/run", run), HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(notBuilder));
        Assert.Equal(Permissions.ReportsBuild, notBuilder.GetProperty("permission").GetString());
        // A field that needs a permission the reader lacks: the officer dimension without reports.officer.
        var officerRows = await Problem.ReadAsync(await analyst.PostAsync("/api/v1/reports/run", new
        {
            definition = new { source = "citations", rows = new[] { "officer" }, measures = new[] { "citations" } },
            parameters = ThisYear,
        }), HttpStatusCode.Forbidden);
        Assert.Equal(Permissions.ReportsOfficer, officerRows.GetProperty("permission").GetString());

        var unknown = await Problem.ReadAsync(await analyst.PostAsync("/api/v1/reports/run", new
        {
            definition = new { source = "offenses", rows = new[] { "victim-name" }, measures = new[] { "offenses" } },
            parameters = ThisYear,
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(unknown));
        Assert.True(unknown.GetProperty("errors").TryGetProperty("Definition.Rows", out _));
        var standardChoice = await Problem.ReadAsync(await analyst.PostAsync("/api/v1/reports/run", new
        {
            definition = Definition(), parameters = new { relative = "YearToDate", areas = new[] { "78701" } },
        }), HttpStatusCode.BadRequest);
        Assert.True(standardChoice.GetProperty("errors").TryGetProperty("Parameters.Areas", out _));

        // Over 5,000 figures: ten years by day, two measures.
        var tooLarge = await analyst.PostAsync("/api/v1/reports/run", new
        {
            definition = new { source = "offenses", columns = "period", grouping = "Day", measures = new[] { "offenses", "incidents.distinct" } },
            parameters = new { from = "2017-01-01", to = "2026-12-31" },
        });
        Assert.Equal("report-too-large", Problem.Code(await Problem.ReadAsync(tooLarge, HttpStatusCode.UnprocessableEntity)));

        var missing = await analyst.PostAsync($"/api/v1/reports/saved/{Guid.NewGuid()}/run", ThisYear);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(missing, HttpStatusCode.NotFound)));
        // An officer may run but not build: saving is refused.
        var save = await officer.PostAsync("/api/v1/reports/saved", new { name = "Mine", definition = Definition() });
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(save, HttpStatusCode.Forbidden)));

        // A builder report's PDF and CSV are not built yet: the export refuses its reference rather than reading a
        // missing standard key.
        var export = await Problem.ReadAsync(await analyst.PostAsync("/api/v1/reports/export", new
        {
            report = new { definition = Definition() }, format = "Csv", parameters = ThisYear,
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(export));
        Assert.True(export.GetProperty("errors").TryGetProperty("Report", out _));
    }

    [Fact]
    public async Task The_routes_are_in_the_openapi_document()
    {
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, await NewAgencyAsync()));
        var paths = (await JsonAsync(await analyst.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/v1/reports/run", "/api/v1/reports/rows", "/api/v1/reports/saved", "/api/v1/reports/saved/{id}",
                     "/api/v1/reports/saved/{id}/run", "/api/v1/reports/saved/{id}/sharing", "/api/v1/reports/code-groups",
                     "/api/v1/reports/code-groups/{id}", "/api/v1/reports/code-groups/{id}/sharing",
                 })
            Assert.True(paths.TryGetProperty(path, out _), path);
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
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
