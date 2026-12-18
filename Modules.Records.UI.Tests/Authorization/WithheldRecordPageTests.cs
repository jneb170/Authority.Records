using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Access review, roadmap 1.3, on the real host: pages that showed a record type the reader cannot read as none, or
/// led them to a page they cannot open. A role an agency left with <c>case.read</c> but without <c>incident.read</c>
/// got the Cases link, an empty list and "case not found"; the arrest and citation create pages offered incidents to a
/// role that cannot read them and went back to an incident it cannot open (their addresses now redirect, and only a
/// reader of incidents is sent to the incident: <c>ClassicRedirectTests</c>, classic retirement A1); the name merge
/// preview said "0 arrests" to a reviewer who cannot read arrests (the page went in B9; its preview, over the API, gives
/// none). Each test uses an agency of its own, its roles edited before anyone signs in.
/// </summary>
public sealed class WithheldRecordPageTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    // The menu's link to the React case list (classic retirement A2), a plain anchor.
    private const string CasesLink = "href=\"/app/cases\"";

    // The removed list's and case page's addresses (classic retirement A2 and B17) keep the pages' two policies on their
    // redirects, so they are refused alike (ClassicRedirectTests).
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
        // Nothing of the page: its own heading (PageHeader) is not rendered.
        Assert.DoesNotContain("class=\"page-header-title\"", html);
    }

    [Fact]
    public async Task The_cases_link_is_shown_only_to_a_role_that_reads_cases_and_incidents()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor, Without(RoleNames.Supervisor, Permissions.IncidentRead));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        // The classic arrest page shows the menu: the name list that did went in classic retirement B8.
        var arrest = await ApiRecords.CreateArrestAsync(officer);
        var number = (await ApiRecords.JsonAsync(await officer.GetAsync($"/api/v1/arrests/{arrest}"))).GetProperty("recordNumber").GetInt64();

        Assert.DoesNotContain(CasesLink, await PageAsync(supervisor, $"/arrests/{number}"));
        Assert.Contains(CasesLink, await PageAsync(officer, $"/arrests/{number}")); // the arrangement is real: the officer reads both
    }

    [Fact]
    public void After_a_delete_the_incident_is_the_way_back_only_for_a_reader_of_incidents()
    {
        // The classic arrest page uses this after a delete.
        Assert.Equal("/app/incidents/by-number/10005", IncidentReturnLinks.Or(10005, canReadIncidents: true, "/arrests/7"));
        Assert.Equal("/arrests/7", IncidentReturnLinks.Or(10005, canReadIncidents: false, "/arrests/7"));
        Assert.Equal("/app/citations", IncidentReturnLinks.Or(null, canReadIncidents: true, "/app/citations"));
    }

    [Fact]
    public async Task The_name_merge_preview_gives_only_the_counts_of_record_types_the_reviewer_can_read()
    {
        // The merge page went in classic retirement B9: the React merge screen shows the counts the preview gives, and
        // leaves out a withheld one (web/src/features/names/duplicates/mergeChoices.ts, linkedCounts).
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records, Without(RoleNames.Records, Permissions.ArrestRead));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var first = await CreatePersonNumberAsync(supervisor);
        var second = await CreatePersonNumberAsync(supervisor);

        async Task<JsonElement> PreviewAsync(ApiClient who) => await ApiRecords.JsonAsync(await who.PostAsync(
            "/api/v1/names/merge-preview", new { firstRecordNumber = first, secondRecordNumber = second }));

        var withheld = (await PreviewAsync(records)).GetProperty("first");
        Assert.Equal(JsonValueKind.Null, withheld.GetProperty("arrests").ValueKind);
        Assert.Equal((0, 0), (withheld.GetProperty("citations").GetInt32(), withheld.GetProperty("filings").GetInt32()));

        var reader = (await PreviewAsync(supervisor)).GetProperty("first");
        Assert.Equal((0, 0), (reader.GetProperty("arrests").GetInt32(), reader.GetProperty("citations").GetInt32()));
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
