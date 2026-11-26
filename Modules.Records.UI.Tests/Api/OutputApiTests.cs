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
    public async Task Another_agencys_record_is_404_with_nothing_of_it_in_the_body()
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
    public async Task A_list_export_is_a_logged_csv_and_needs_records_export()
    {
        var agency = Guid.NewGuid();
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await CreateIncidentAsync(officer, "Exported over the API");

        var csv = Encoding.UTF8.GetString(await FileAsync(
            await records.PostAsync("/api/v1/incidents/export", new { sort = "created", descending = true }), "text/csv"));
        Assert.Contains("Exported over the API", csv);
        await FileAsync(await records.PostAsync("/api/v1/locations/export"), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/names/export", new { nameContains = "nobody-by-this-name" }), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/arrests/export", new { arrestedFrom = "2026-01-01" }), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/citations/export", new { isIssued = true }), "text/csv");
        await FileAsync(await records.PostAsync("/api/v1/cases/export"), "text/csv");
        Assert.Equal(1, await host.RecordOutputCountAsync(agency, RecordOutputs.IncidentList));

        // Officers do not hold records.export by default.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/incidents/export"), HttpStatusCode.Forbidden)));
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
            "/api/v1/names/export", "/api/v1/locations/export", "/api/v1/cases/export",
        })
            Assert.True(paths.TryGetProperty(path, out var operations) && operations.TryGetProperty("post", out _), path);
    }
}
