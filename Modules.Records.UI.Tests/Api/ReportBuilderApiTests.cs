using Authority.Records.Testing;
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

    /// <summary>The year of the incident <see cref="ApiRecords"/> makes. A test that looks for it names the days: "this year" stops holding it at New Year.</summary>
    private static readonly object TheIncidentsYear = new { from = "2026-01-01", to = "2026-12-31" };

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
    public async Task A_shared_reports_officer_and_investigator_filter_values_are_withheld_from_a_reader_without_reports_officer()
    {
        var agency = await NewAgencyAsync();
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        await host.BuildReportFactsAsync();
        const string Badge = "badge:4471";
        // Someone other than the owner, whose id the report carries anyway.
        var investigator = (await host.CreateUserAsync(RoleNames.Investigator, agency)).UserId.ToString();

        async Task<Guid> SharedAsync(string name, object definition)
        {
            var saved = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/saved", new { name, definition }), HttpStatusCode.Created);
            var id = saved.GetProperty("id").GetGuid();
            await JsonAsync(await supervisor.PutAsync($"/api/v1/reports/saved/{id}/sharing",
                new { sharing = "Agency", expectedVersion = saved.GetProperty("version").GetGuid() }));
            return id;
        }
        var byOfficer = await SharedAsync("Citations by month", new
        {
            source = "citations", columns = "period", grouping = "Month", measures = new[] { "citations" },
            filters = new[] { new { field = "officer", values = new[] { Badge } }, new { field = "hour", values = new[] { "8" } } },
        });
        var byInvestigator = await SharedAsync("Open cases", new
        {
            source = "cases", rows = new[] { "case-state" }, measures = new[] { "cases" },
            filters = new[] { new { field = "investigator", values = new[] { investigator } } },
        });

        // The officer may run reports shared with them, but not per-officer ones: the filter's field stays, its values
        // are withheld and named, and nothing else of the definition changes.
        foreach (var reader in new[] { officer, admin })
        {
            var read = await reader.GetAsync($"/api/v1/reports/saved/{byOfficer}");
            var text = await read.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            // Not a bare DoesNotContain: the report's timestamps, ids and row version hold four given digits now and then.
            IdentifierLeakAssert.NotInJson(text, "4471");
            var filters = JsonDocument.Parse(text).RootElement.GetProperty("definition").GetProperty("filters").EnumerateArray().ToList();
            Assert.Empty(filters.Single(f => f.GetProperty("field").GetString() == "officer").GetProperty("values").EnumerateArray());
            Assert.Equal(["8"], filters.Single(f => f.GetProperty("field").GetString() == "hour").GetProperty("values").EnumerateArray().Select(v => v.GetString()));
            var withheld = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("notIncluded").EnumerateArray());
            Assert.Contains("Officer on the citation", withheld.GetProperty("what").GetString());
            Assert.Equal($"needs {Permissions.ReportsOfficer}", withheld.GetProperty("reason").GetString());

            var cases = await reader.GetAsync($"/api/v1/reports/saved/{byInvestigator}");
            var casesText = await cases.Content.ReadAsStringAsync();
            Assert.DoesNotContain(investigator, casesText, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(JsonDocument.Parse(casesText).RootElement.GetProperty("definition").GetProperty("filters")[0].GetProperty("values").EnumerateArray());
        }

        // Its run is refused, naming the permission and none of the values.
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/reports/saved/{byOfficer}/run", ThisYear), HttpStatusCode.Forbidden);
        Assert.Equal(Permissions.ReportsOfficer, refused.GetProperty("permission").GetString());
        IdentifierLeakAssert.NotInJson(refused.GetRawText(), "4471"); // its traceId is random hex

        // The supervisor holds reports.officer: the values, nothing withheld, and a run whose captions name no officer.
        var own = await JsonAsync(await supervisor.GetAsync($"/api/v1/reports/saved/{byOfficer}"));
        Assert.Equal([Badge], own.GetProperty("definition").GetProperty("filters")[0].GetProperty("values").EnumerateArray().Select(v => v.GetString()));
        Assert.Empty(own.GetProperty("notIncluded").EnumerateArray());
        var run = await JsonAsync(await supervisor.PostAsync($"/api/v1/reports/saved/{byOfficer}/run", ThisYear));
        var captions = run.GetProperty("metadata").GetProperty("captions").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Contains("Citation counts are not a quota or a measure of officer performance.", captions);
        Assert.DoesNotContain(captions, c => c.Contains("4471"));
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
            parameters = TheIncidentsYear,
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

        // A definition's file takes the builder's parameters only: a standard report's choice is refused on the body's own name.
        var export = await Problem.ReadAsync(await analyst.PostAsync("/api/v1/reports/export", new
        {
            report = new { definition = Definition() }, format = "Csv", parameters = new { relative = "YearToDate", rows = "fbi-category" },
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(export));
        Assert.True(export.GetProperty("errors").TryGetProperty("Parameters.Rows", out _));
    }

    [Fact]
    public async Task A_custom_reports_files_are_served_its_list_naming_every_record_it_holds_and_its_figures_none()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateCompleteIncidentAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incident}/open"));
        await host.BuildReportFactsAsync();
        var list = new { definition = new { source = "incidents", output = "Rows", rowFields = new[] { "status", "owning-unit" } } };

        // The list as a CSV: every record it holds is named on the export's access row (D32), and logged as a list of records.
        var csv = await supervisor.PostAsync("/api/v1/reports/export", new { report = list, format = "csv", parameters = TheIncidentsYear });
        Assert.True(csv.StatusCode == HttpStatusCode.OK, await csv.Content.ReadAsStringAsync());
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", csv.Content.Headers.ContentDisposition?.DispositionType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("Record type,Record,Number,Date (occurred),Status,Owning unit", text);
        Assert.Contains("\r\nIncident,", text);
        var rows = await host.AuditRowsForAsync(account.UserId);
        var exported = Assert.Single(rows, r => r.RequestName == "ExportReportResultCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditKind.Export.ToString()), (exported.Outcome, exported.Category));
        Assert.Contains(await NamedAsync(exported), s => s.Type == "Incident" && s.Id == incident);
        Assert.Contains(rows, r => r.Message.StartsWith("Report list of records export prepared (CSV, ", StringComparison.Ordinal)
            && r.Message.Contains("custom report (not saved);", StringComparison.Ordinal));

        // Its figures as a PDF name no record.
        var pdf = await supervisor.PostAsync("/api/v1/reports/export", new { report = new { definition = Definition() }, format = "pdf", parameters = TheIncidentsYear });
        Assert.True(pdf.StatusCode == HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("custom-report-P-", pdf.Content.Headers.ContentDisposition?.FileNameStar ?? pdf.Content.Headers.ContentDisposition?.FileName);
        var printed = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "ExportReportResultCommand").OrderBy(r => r.OccurredOnUtc).Last();
        Assert.Empty(await NamedAsync(printed));

        // An officer prints but does not export records in bulk: the list as a PDF names the permission it needs (D32).
        var saved = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/saved", new { name = "Incidents listed", definition = list.definition }), HttpStatusCode.Created);
        await JsonAsync(await supervisor.PutAsync($"/api/v1/reports/saved/{saved.GetProperty("id").GetGuid()}/sharing",
            new { sharing = "Agency", expectedVersion = saved.GetProperty("version").GetGuid() }));
        var refused = await Problem.ReadAsync(await officer.PostAsync("/api/v1/reports/export", new
        {
            report = new { savedReportId = saved.GetProperty("id").GetGuid() }, format = "pdf", parameters = ThisYear,
        }), HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(refused));
        Assert.Equal(Permissions.RecordsExport, refused.GetProperty("permission").GetString());
        // A saved report the officer may not run is not found.
        var missing = await officer.PostAsync("/api/v1/reports/export", new { report = new { savedReportId = Guid.NewGuid() }, format = "pdf", parameters = ThisYear });
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(missing, HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task The_officers_a_report_may_filter_on_are_listed_to_a_holder_audited_and_refused_to_anyone_else()
    {
        var agency = await NewAgencyAsync();
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        using var officer = await host.SignedInAsync(officerAccount);
        var officerName = await CreatePersonAsync(officer);
        await IssuedCitationAsync(officer, agency, officerName, "Ofc. Rivera", "77");
        var smiths = await IssuedCitationAsync(officer, agency, null, "J. Smith", " 4471 ");
        await host.BuildReportFactsAsync();

        // A holder of reports.officer and reports.build: the officers on the citations they may open, by name (D16).
        var listed = await JsonAsync(await supervisor.GetAsync("/api/v1/reports/officers"));
        Assert.Equal(
            [("badge:4471", "J. Smith (4471)"), ($"name:{officerName:D}", "Ofc. Rivera (77)")],
            listed.EnumerateArray().Select(o => (o.GetProperty("key").GetString(), o.GetProperty("label").GetString())));
        // Nothing but the key and the label leaves the server.
        Assert.All(listed.EnumerateArray(), o => Assert.Equal(["key", "label"], o.EnumerateObject().Select(p => p.Name)));
        Assert.Empty((await JsonAsync(await supervisor.GetAsync("/api/v1/reports/investigators"))).EnumerateArray());
        // Audited as a List naming every officer listed: the name record, or for a badge alone the citation its label is from.
        var row = Assert.Single(await host.AuditRowsForAsync(supervisorAccount.UserId), r => r.RequestName == "GetReportOfficersQuery");
        Assert.Equal((AuditKind.List.ToString(), AuditOutcomes.Succeeded), (row.Category, row.Outcome));
        Assert.Equal(
            [(AuditSubjects.Citation, smiths), (AuditSubjects.Name, officerName)],
            (await NamedAsync(row)).OrderBy(s => s.Type, StringComparer.Ordinal));

        // Each key is a value the officer filter takes.
        foreach (var key in new[] { "badge:4471", $"name:{officerName:D}" })
        {
            var run = await JsonAsync(await supervisor.PostAsync("/api/v1/reports/run", new
            {
                definition = new { source = "citations", measures = new[] { "citations" }, filters = new[] { new { field = "officer", values = new[] { key } } } },
                parameters = new { from = "2026-11-01", to = "2026-11-30" },
            }));
            Assert.Equal(1m, run.GetProperty("rows")[0].GetProperty("cells")[0].GetProperty("value").GetDecimal());
        }

        // The officer holds neither reports.officer nor reports.build: refused, naming the first, with nothing listed, and audited.
        var refused = await Problem.ReadAsync(await officer.GetAsync("/api/v1/reports/officers"), HttpStatusCode.Forbidden);
        Assert.Equal("report-needs-permission", Problem.Code(refused));
        Assert.Equal(Permissions.ReportsOfficer, refused.GetProperty("permission").GetString());
        IdentifierLeakAssert.NotInJson(refused.GetRawText(), "4471"); // its traceId is random hex
        var denied = Assert.Single(await host.AuditRowsForAsync(officerAccount.UserId), r => r.RequestName == "GetReportOfficersQuery");
        Assert.NotEqual(AuditOutcomes.Succeeded, denied.Outcome);
        Assert.Empty(await NamedAsync(denied));
        var investigators = await Problem.ReadAsync(await officer.GetAsync("/api/v1/reports/investigators"), HttpStatusCode.Forbidden);
        Assert.Equal(Permissions.ReportsOfficer, investigators.GetProperty("permission").GetString());
        // With keys, still refused without reports.officer.
        Assert.Equal(Permissions.ReportsOfficer, (await Problem.ReadAsync(
            await officer.GetAsync("/api/v1/reports/officers?keys=badge:4471"), HttpStatusCode.Forbidden)).GetProperty("permission").GetString());

        // A sharee who holds reports.officer but not reports.build (the owner's ruling on #496): refused the whole list, but
        // a saved filter's values are named, only those, and only they are on the audit row; the keys asked are not kept.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.ReportsBuild).ToArray());
        var shareeAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var sharee = await host.SignedInAsync(shareeAccount);
        Assert.Equal(Permissions.ReportsBuild, (await Problem.ReadAsync(
            await sharee.GetAsync("/api/v1/reports/officers"), HttpStatusCode.Forbidden)).GetProperty("permission").GetString());
        var named = await JsonAsync(await sharee.GetAsync("/api/v1/reports/officers?keys=badge:4471&keys=badge:q7z&keys=none"));
        Assert.Equal([("badge:4471", "J. Smith (4471)")],
            named.EnumerateArray().Select(o => (o.GetProperty("key").GetString(), o.GetProperty("label").GetString())));
        var keyed = Assert.Single(await host.AuditRowsForAsync(shareeAccount.UserId),
            r => r.RequestName == "GetReportOfficersQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal([(AuditSubjects.Citation, smiths)], await NamedAsync(keyed));
        Assert.DoesNotContain("Q7Z", keyed.Payload + keyed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty((await JsonAsync(await sharee.GetAsync($"/api/v1/reports/investigators?keys={Guid.NewGuid()}"))).EnumerateArray());
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await sharee.GetAsync($"/api/v1/reports/officers?{string.Join('&', Enumerable.Range(0, 51).Select(i => $"keys=badge:{i}"))}"),
            HttpStatusCode.BadRequest)));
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
                     "/api/v1/reports/code-groups/{id}", "/api/v1/reports/code-groups/{id}/sharing", "/api/v1/reports/officers",
                     "/api/v1/reports/investigators",
                     "/api/v1/charges/labels",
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

    /// <summary>A citation issued through the API, printing the officer given (a name record, or a badge alone).</summary>
    private async Task<Guid> IssuedCitationAsync(ApiClient client, Guid agency, Guid? officerNameId, string officerName, string badge)
    {
        var court = await host.AddPicklistItemAsync(agency, PicklistTypes.Court, $"MC{Guid.NewGuid():N}"[..8], "Municipal Court");
        var source = await host.AddPicklistItemAsync(agency, PicklistTypes.ViolationSourceType, $"ST{Guid.NewGuid():N}"[..8], "State Statute");
        var location = await CreateLocationAsync(client);
        var locationNumber = (await JsonAsync(await client.GetAsync($"/api/v1/locations/{location}"))).GetProperty("recordNumber").GetInt64();
        long? officerNumber = officerNameId is { } nameId
            ? (await JsonAsync(await client.GetAsync($"/api/v1/names/{nameId}"))).GetProperty("recordNumber").GetInt64()
            : null;
        var created = await JsonAsync(await client.PostAsync("/api/v1/citations", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", entryTimeZoneId = "America/Chicago",
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding, 45 in a 30",
            issueDate = "2026-11-20T14:30:00",
            entryTimeZoneId = "America/Chicago",
            courtId = court,
            citationNum = created.GetProperty("citationNum").GetString(),
            locationId = location,
            atTimeOfName = new
            {
                nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada",
                primaryAddress = new { locationId = location, locationRecordNumber = locationNumber, address = "1 Main St, Plano" },
            },
            officerProfile = new { sourceNameId = officerNameId, sourceNameRecordNumber = officerNumber, officerName, badgeOrIdentifier = badge },
            offenseDetails = new
            {
                violationSourceTypeId = source, violationSection = "TRC 545.351",
                courtAppearanceDateTime = "2026-12-15T09:00:00", courtAppearanceLocationId = location,
            },
        }));
        Assert.True((await JsonAsync(await client.PostAsync($"/api/v1/citations/{id}/issue"))).GetProperty("isIssued").GetBoolean());
        return id;
    }

    private async Task<Guid> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
