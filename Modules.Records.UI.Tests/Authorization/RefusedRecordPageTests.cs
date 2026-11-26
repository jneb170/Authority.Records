using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// QA, roadmap 1.3, on the real host: a Supervisor of an agency that switched citations off opened <c>/citations</c>
/// and got its heading and search filter above "You don't have permission to do this."; and incident 10005's
/// Citations section said "No citations recorded" over a linked citation. Now a page of a switched-off module answers
/// with a plain "{Module} is switched off for this agency" page, a page of a record type the role cannot read is not
/// found, and a section, column or count of a record type the user cannot read is withheld, never shown as none.
/// Each test uses an agency of its own (with its row in the accounts database, so the active agency resolves), and
/// edits its roles before anyone in it signs in, while nothing has cached them.
/// </summary>
public sealed class RefusedRecordPageTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string RoleMessage = "Your role doesn";

    /// <summary>The citations list's search filter, which the refused page used to show above the error.</summary>
    private const string CitationFilter = "aria-controls=\"citation-filter-body\"";

    /// <summary>A record page's own heading (PageHeader), which a refused page must not show.</summary>
    private const string PageHeading = "class=\"page-header-title\"";

    [Theory]
    [InlineData("/citations")]
    [InlineData("/citations/10005")]
    [InlineData("/citations/create")]
    [InlineData("/incidents/10005/citations/7")]
    public async Task A_page_of_a_switched_off_module_says_so_and_shows_nothing_of_the_page(string path)
    {
        var agency = await NewAgencyAsync();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var list = await supervisor.GetAsync("/citations");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listHtml = await list.Content.ReadAsStringAsync();
        Assert.Contains(CitationFilter, listHtml);
        Assert.Contains(PageHeading, listHtml);

        await SwitchAsync(admin, ModuleCatalog.Citations, enabled: false);

        var refused = await supervisor.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied?module=citations", refused.Headers.Location?.OriginalString);
        var html = await (await supervisor.GetAsync(refused.Headers.Location!.OriginalString)).Content.ReadAsStringAsync();
        Assert.Contains("Citations is switched off for this agency", html);
        Assert.Contains("data-module-switched-off=\"citations\"", html);
        Assert.DoesNotContain(RoleMessage, html);
        Assert.DoesNotContain(CitationFilter, html);
        Assert.DoesNotContain(PageHeading, html);
        Assert.DoesNotContain("You don&#x27;t have permission to do this", html);
    }

    [Theory]
    [InlineData("/cases")]
    [InlineData("/incidents/10005/case")]
    public async Task A_case_page_says_cases_is_switched_off_and_why_when_incidents_are(string path)
    {
        var agency = await NewAgencyAsync();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        await SwitchAsync(admin, ModuleCatalog.Incidents, enabled: false);

        var refused = await supervisor.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal("/account/access-denied?module=cases", refused.Headers.Location?.OriginalString);
        var html = await (await supervisor.GetAsync(refused.Headers.Location!.OriginalString)).Content.ReadAsStringAsync();
        Assert.Contains("Cases is switched off for this agency", html);
        Assert.Contains("It needs Incidents", html);
        Assert.DoesNotContain(RoleMessage, html);
    }

    [Fact]
    public async Task The_access_denied_page_does_not_claim_a_module_is_off_when_it_is_on()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var html = await (await supervisor.GetAsync("/account/access-denied?module=citations")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("switched off", html);
        Assert.Contains(RoleMessage, html);
    }

    [Theory]
    [InlineData("/citations")]
    [InlineData("/citations/10005")]
    public async Task A_page_of_a_record_type_the_role_cannot_read_is_not_found(string path)
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, Without(RoleNames.Supervisor, Permissions.CitationRead));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var response = await supervisor.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Page not found", html);
        Assert.DoesNotContain(CitationFilter, html);
        Assert.DoesNotContain(PageHeading, html);
        Assert.DoesNotContain(RoleMessage, html);
        Assert.DoesNotContain("switched off", html);
    }

    [Fact]
    public async Task The_incident_page_leaves_out_the_citations_section_of_a_role_that_cannot_read_citations()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, Without(RoleNames.Supervisor, Permissions.CitationRead));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await ApiRecords.CreateIncidentAsync(supervisor);
        var number = (await ApiRecords.JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("recordNumber").GetInt64();

        var page = await supervisor.GetAsync($"/incidents/{number}");
        var html = await page.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("data-section=\"arrests\"", html);
        Assert.DoesNotContain("data-section=\"citations\"", html);
        Assert.DoesNotContain("No citations recorded", html);

        // An officer of the same agency, whose role still reads citations, gets the section: the arrangement is real.
        var officerHtml = await (await officer.GetAsync($"/incidents/{number}")).Content.ReadAsStringAsync();
        Assert.Contains("data-section=\"citations\"", officerHtml);
    }

    [Fact]
    public async Task The_incident_list_and_API_withhold_arrest_counts_from_a_role_that_cannot_read_arrests()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, Without(RoleNames.Officer, Permissions.ArrestRead));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await ApiRecords.CreateIncidentAsync(supervisor);

        var officerRows = (await ApiRecords.JsonAsync(await officer.GetAsync("/api/v1/incidents"))).GetProperty("page").GetProperty("items");
        var supervisorRows = (await ApiRecords.JsonAsync(await supervisor.GetAsync("/api/v1/incidents"))).GetProperty("page").GetProperty("items");
        Assert.Equal(JsonValueKind.Null, Assert.Single(officerRows.EnumerateArray()).GetProperty("arrestCount").ValueKind);
        Assert.Equal(0, Assert.Single(supervisorRows.EnumerateArray()).GetProperty("arrestCount").GetInt32());

        var officerList = await (await officer.GetAsync("/incidents")).Content.ReadAsStringAsync();
        var supervisorList = await (await supervisor.GetAsync("/incidents")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Sort by Arrests", officerList);
        Assert.Contains("Sort by Arrests", supervisorList);
    }

    private static string[] Without(string role, string permission) =>
        [.. RolePermissions.For(role).Where(p => p != permission)];

    private static async Task SwitchAsync(ApiClient admin, string module, bool enabled)
    {
        var response = await admin.PutAsync($"/api/v1/modules/{module}", new { enabled, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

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
