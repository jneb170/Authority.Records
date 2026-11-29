using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Access review, roadmap 1.3, on the real host: pages that showed a record type the reader cannot read as none, or
/// led them to a page they cannot open. A role an agency left with <c>case.read</c> but without <c>incident.read</c>
/// got the Cases link, an empty list and "case not found"; the arrest and citation create pages offered incidents to a
/// role that cannot read them and went back to an incident it cannot open; the name merge preview said "0 arrests" to
/// a reviewer who cannot read arrests. Each test uses an agency of its own, its roles edited before anyone signs in.
/// </summary>
public sealed class WithheldRecordPageTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string CasesLink = "href=\"cases\"";

    [Theory]
    [InlineData("/cases")]
    [InlineData("/incidents/10005/case")]
    public async Task A_case_page_is_not_found_for_a_role_that_reads_cases_but_not_incidents(string path)
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, Without(RoleNames.Supervisor, Permissions.IncidentRead));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var response = await supervisor.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Page not found", html);
        Assert.DoesNotContain("case-queue-tabs", html);
    }

    [Fact]
    public async Task The_cases_link_is_shown_only_to_a_role_that_reads_cases_and_incidents()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, Without(RoleNames.Supervisor, Permissions.IncidentRead));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        Assert.DoesNotContain(CasesLink, await PageAsync(supervisor, "/names"));
        Assert.Contains(CasesLink, await PageAsync(officer, "/names")); // the arrangement is real: the officer reads both
    }

    [Fact]
    public async Task The_arrest_create_page_opened_from_an_incident_offers_no_incident_to_a_role_that_cannot_read_them()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, Without(RoleNames.Officer, Permissions.IncidentRead));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var html = await PageAsync(officer, "/incidents/10005/arrests/create");
        Assert.DoesNotContain("Primary Incident", html);
        Assert.DoesNotContain("Assign Incident", html);
        Assert.DoesNotContain("Additional Incident Links", html);
        Assert.DoesNotContain("href=\"/incidents/10005\"", html);
        Assert.Contains("href=\"/arrests\"", html); // Cancel goes to the arrests, not to an incident they cannot open

        var reader = await PageAsync(supervisor, "/incidents/10005/arrests/create");
        Assert.Contains("Primary Incident", reader);
        Assert.Contains("href=\"/incidents/10005\"", reader);
    }

    [Fact]
    public async Task The_citation_create_page_opened_from_an_incident_goes_back_to_the_citations_for_a_role_that_cannot_read_incidents()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, Without(RoleNames.Officer, Permissions.IncidentRead));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await ApiRecords.CreateIncidentAsync(supervisor); // so a reader of incidents has one to link

        var html = await PageAsync(officer, "/incidents/10005/citations/create");
        Assert.DoesNotContain("Link to Incident", html);
        Assert.DoesNotContain("href=\"/incidents/10005\"", html);
        Assert.Contains("href=\"/citations\"", html);

        var reader = await PageAsync(supervisor, "/incidents/10005/citations/create");
        Assert.Contains("Link to Incident", reader);
        Assert.Contains("href=\"/incidents/10005\"", reader);
    }

    [Fact]
    public void After_a_save_or_a_delete_an_incident_page_is_the_way_back_only_for_a_reader_of_incidents()
    {
        // The arrest and citation create pages after a save, and their record pages after a delete, use this.
        Assert.Equal("/incidents/10005", IncidentReturnLinks.Or(10005, canReadIncidents: true, "/arrests/7"));
        Assert.Equal("/arrests/7", IncidentReturnLinks.Or(10005, canReadIncidents: false, "/arrests/7"));
        Assert.Equal("/citations", IncidentReturnLinks.Or(null, canReadIncidents: true, "/citations"));
        Assert.False(IncidentReturnLinks.FromReadableIncident(10005, canReadIncidents: false));
        Assert.True(IncidentReturnLinks.FromReadableIncident(10005, canReadIncidents: true));
    }

    [Fact]
    public async Task The_name_merge_preview_shows_only_the_counts_of_record_types_the_reviewer_can_read()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records, Without(RoleNames.Records, Permissions.ArrestRead));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var first = await CreatePersonNumberAsync(supervisor);
        var second = await CreatePersonNumberAsync(supervisor);
        var path = $"/names/merge?first={first}&second={second}";

        var html = await PageAsync(records, path);
        Assert.Contains($"data-merge-counts=\"{first}\"", html);
        Assert.DoesNotContain("arrests,", html);
        Assert.Contains("In your agency: 0 citations, 0 filings", html);

        var reader = await PageAsync(supervisor, path);
        Assert.Contains("In your agency: 0 arrests, 0 citations, 0 filings", reader);
    }

    private async Task<string> PageAsync(ApiClient client, string path)
    {
        var response = await client.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
        return html;
    }

    private static async Task<long> CreatePersonNumberAsync(ApiClient client)
    {
        var created = await ApiRecords.JsonAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = $"Merge{Guid.NewGuid():N}", firstName = "Pat" }), HttpStatusCode.Created);
        return created.GetProperty("name").GetProperty("recordNumber").GetInt64();
    }

    private static string[] Without(string role, string permission) =>
        [.. RolePermissions.For(role).Where(p => p != permission)];

    /// <summary>A new agency in the test jurisdiction, with its row in the accounts database.</summary>
    private async Task<Guid> NewAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var code = Guid.NewGuid().ToString("N")[..6];
        var agency = global::Shared.Infrastructure.Identity.Agency.Create(ApiTestHost.JurisdictionId, $"Test PD {code}", code);
        accounts.Agencies.Add(agency);
        await accounts.SaveChangesAsync();
        return agency.Id;
    }
}
