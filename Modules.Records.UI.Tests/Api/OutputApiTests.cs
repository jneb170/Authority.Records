using System.Net;
using System.Text;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Prints and exports through the HTTP API (roadmap 1.7): a report as a PDF and a list as CSV, each sent as the
/// pages send it, logged before it is handed out, refused without its permission, and never served for another
/// agency's record.
/// </summary>
public sealed class OutputApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static async Task<byte[]> FileAsync(HttpResponseMessage response, string mediaType)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
        return await response.Content.ReadAsByteArrayAsync();
    }

    [Fact]
    public async Task An_incident_report_is_a_logged_pdf_by_id_or_record_number()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer, "Printed over the API");
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("recordNumber").GetInt64();

        var byId = await officer.PostAsync($"/api/v1/incidents/{id}/report",
            new { sections = new[] { PrintSections.Narratives }, recipient = "District Attorney" });
        var pdf = await FileAsync(byId, "application/pdf");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.EndsWith(".pdf", byId.Content.Headers.ContentDisposition?.FileNameStar ?? byId.Content.Headers.ContentDisposition?.FileName);

        // No body: the agency's default sections.
        await FileAsync(await officer.PostAsync($"/api/v1/incidents/by-number/{recordNumber}/report"), "application/pdf");

        Assert.Equal(2, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentReport));
    }

    [Fact]
    public async Task A_name_record_is_a_logged_pdf_by_id_or_record_number_and_takes_no_sections()
    {
        // Classic retirement B10: the name print is the PDF every other record print is.
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreatePersonAsync(officer);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/names/{id}"))).GetProperty("recordNumber").GetInt64();

        var byId = await officer.PostAsync($"/api/v1/names/{id}/report", new { recipient = "Court" });
        var pdf = await FileAsync(byId, "application/pdf");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.StartsWith($"Name-{recordNumber}-", byId.Content.Headers.ContentDisposition?.FileNameStar ?? byId.Content.Headers.ContentDisposition?.FileName);
        await FileAsync(await officer.PostAsync($"/api/v1/names/by-number/{recordNumber}/report"), "application/pdf");
        Assert.Equal(2, await host.RecordOutputCountAsync(agency, RecordOutputs.NamePrint));

        // A section asked for is refused, not ignored; a name that does not exist is 404. Neither is logged.
        var sections = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{id}/report", new { sections = new[] { PrintSections.Narratives } }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(sections));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{Guid.NewGuid()}/report"), HttpStatusCode.NotFound)));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency, RecordOutputs.NamePrint));

        // An auditor reads names but may not print them.
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await auditor.PostAsync($"/api/v1/names/{id}/report"), HttpStatusCode.Forbidden)));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency, RecordOutputs.NamePrint));
    }

    [Fact]
    public async Task A_print_without_the_antiforgery_token_is_refused_and_not_logged()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);

        var response = await officer.SendAsync(HttpMethod.Post, $"/api/v1/incidents/{id}/report", null, withToken: false);

        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        Assert.Equal(0, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentReport));
    }

    [Fact]
    public async Task A_role_without_records_print_gets_403_and_nothing_is_logged()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsPrint).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);

        var problem = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/report"), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(problem));
        Assert.Equal(0, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentReport));
    }

    [Fact]
    public async Task Another_agencys_or_a_missing_record_is_404_with_nothing_of_it_in_the_body()
    {
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var officerB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var id = await CreateIncidentAsync(officerA, "Agency A's secret burglary");

        var response = await officerB.PostAsync($"/api/v1/incidents/{id}/report");
        var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);

        Assert.Equal("not-found", Problem.Code(problem));
        Assert.DoesNotContain("secret", problem.GetRawText());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officerB.PostAsync($"/api/v1/arrests/{Guid.NewGuid()}/report"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officerB.PostAsync($"/api/v1/cases/{Guid.NewGuid()}/report"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task A_print_needs_the_records_own_read_permission_as_well()
    {
        // Roles edited before anyone in the agency signs in: the host caches an agency's roles for a few minutes, and
        // the Roles page (not this test arrangement) is what clears that cache.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.IncidentRead).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(writer);
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await records.PostAsync($"/api/v1/incidents/{id}/report"), HttpStatusCode.Forbidden)));
        Assert.Equal(0, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentReport));
    }

    [Fact]
    public async Task A_null_body_prints_the_defaults_and_a_text_body_is_415()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);

        var nullBody = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/incidents/{id}/report")
        {
            Content = new StringContent("null", Encoding.UTF8, "application/json"),
        };
        nullBody.Headers.Add("RequestVerificationToken", officer.AntiforgeryToken);
        await FileAsync(await officer.Http.SendAsync(nullBody), "application/pdf");

        var text = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/incidents/{id}/report")
        {
            Content = new StringContent("sections=persons", Encoding.UTF8, "text/plain"),
        };
        text.Headers.Add("RequestVerificationToken", officer.AntiforgeryToken);
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
            await officer.Http.SendAsync(text), HttpStatusCode.UnsupportedMediaType)));
    }

    [Fact]
    public async Task The_case_report_by_incident_number_is_404_without_a_case_and_for_another_agency()
    {
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var officerB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var id = await CreateIncidentAsync(officerA);
        var recordNumber = (await JsonAsync(await officerA.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("recordNumber").GetInt64();

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officerA.PostAsync($"/api/v1/incidents/by-number/{recordNumber}/case/report"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officerB.PostAsync($"/api/v1/incidents/by-number/{recordNumber}/report"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officerB.PostAsync($"/api/v1/arrests/by-number/{long.MaxValue}/report"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task An_unknown_section_or_a_long_recipient_is_400_with_the_validators_field_names()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);

        var problem = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/report",
            new { sections = new[] { "photo" }, recipient = new string('r', 121) }), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        var errors = problem.GetProperty("errors").GetRawText();
        Assert.Contains("Sections", errors);
        Assert.Contains("Recipient", errors);
    }

    [Fact]
    public async Task A_list_export_applies_the_body_filter_is_logged_and_needs_records_export()
    {
        var agency = Guid.NewGuid();
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var tag = Guid.NewGuid().ToString("N")[..8];
        var kept = await CreateIncidentAsync(officer, $"Kept {tag}");
        await CreateIncidentAsync(officer, $"Filtered out {tag}");
        var keptNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{kept}"))).GetProperty("details").GetProperty("incidentNum").GetString();
        await CreatePersonAsync(officer, $"Exportkept{tag}");
        await CreatePersonAsync(officer, $"Exportother{tag}");

        var incidents = Encoding.UTF8.GetString(await FileAsync(
            await records.PostAsync("/api/v1/incidents/export", new { incidentNum = keptNumber, page = 99, pageSize = 1 }), "text/csv"));
        Assert.Contains($"Kept {tag}", incidents);
        Assert.DoesNotContain($"Filtered out {tag}", incidents);

        var names = Encoding.UTF8.GetString(await FileAsync(
            await records.PostAsync("/api/v1/names/export", new { nameContains = $"exportkept{tag}" }), "text/csv"));
        Assert.Contains($"Exportkept{tag}", names);
        Assert.DoesNotContain($"Exportother{tag}", names);

        await FileAsync(await records.PostAsync("/api/v1/locations/export"), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/arrests/export", new { arrestedFrom = "2026-01-01", arrestedTo = "2026-12-31" }), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/citations/export", new { isIssued = true, needsCorrection = false }), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/cases/export", new { queue = 5 }), "text/csv");
        foreach (var type in new[] { RecordOutputs.IncidentList, RecordOutputs.NameList, RecordOutputs.LocationList,
                     RecordOutputs.ArrestList, RecordOutputs.CitationList, RecordOutputs.CaseList })
            Assert.True(await host.RecordOutputCountAsync(agency, type) == 1, type);

        // Officers do not hold records.export by default.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/incidents/export"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task An_export_holds_only_the_callers_agency()
    {
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var recordsB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        var tag = Guid.NewGuid().ToString("N")[..8];
        await CreateIncidentAsync(officerA, $"Agency A only {tag}");

        var csv = Encoding.UTF8.GetString(await FileAsync(await recordsB.PostAsync("/api/v1/incidents/export"), "text/csv"));

        Assert.DoesNotContain(tag, csv);
    }

    [Fact]
    public async Task A_case_queue_the_page_does_not_offer_is_400()
    {
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));

        foreach (var queue in new[] { 7, 99 })
        {
            var problem = await Problem.ReadAsync(await records.PostAsync("/api/v1/cases/export", new { queue }), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty("Queue", out _), problem.GetRawText());
        }
    }

    [Fact]
    public async Task An_export_over_the_agencys_cap_is_422_refused_and_the_refusal_logged()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ExportMaxRows, "100");
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        for (var i = 0; i < 101; i++)
            await CreateIncidentAsync(records, $"Cap test {i}");

        var problem = await Problem.ReadAsync(await records.PostAsync("/api/v1/incidents/export"), (HttpStatusCode)422);

        Assert.Equal("refused", Problem.Code(problem));
        Assert.Contains("more than the 100", problem.GetProperty("detail").GetString());
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentList, RecordOutputs.Refused));
    }

    [Fact]
    public async Task The_print_and_export_routes_are_in_the_OpenAPI_document()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/incidents/{id}/report", "/api/v1/incidents/by-number/{recordNumber}/report",
            "/api/v1/arrests/{id}/report", "/api/v1/arrests/by-number/{recordNumber}/report",
            "/api/v1/cases/{caseId}/report", "/api/v1/incidents/by-number/{recordNumber}/case/report",
            "/api/v1/incidents/export", "/api/v1/arrests/export", "/api/v1/citations/export",
            "/api/v1/names/export", "/api/v1/locations/export", "/api/v1/cases/export", "/api/v1/field-contacts/export",
        })
            Assert.True(paths.TryGetProperty(path, out var operations) && operations.TryGetProperty("post", out _), path);
    }
}
