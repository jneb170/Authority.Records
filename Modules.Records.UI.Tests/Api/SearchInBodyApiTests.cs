using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 15: what a person types into a search box never has to travel in a URL, where proxy logs, browser history and
/// Referer headers keep it. The incident search and the arrest, deleted-arrest (1.25 PR 8), name and location lists each have a POST form that takes
/// the GET's parameters as its body and answers exactly as the GET does, under the same permission, limits and
/// antiforgery rule as every other POST.
/// </summary>
public sealed class SearchInBodyApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task EachPostSearch_AnswersAsItsGet_WithTheFiltersInTheBody()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var marker = $"body{Guid.NewGuid():N}"[..16];

        var incidents = new List<Guid>();
        for (var i = 0; i < 3; i++)
            incidents.Add(await CreateIncidentAsync(officer, $"{marker} {i}"));
        var nameId = await CreatePersonAsync(officer, $"Q{marker}");
        var arrestId = await CreateArrestAsync(officer, nameId);
        var street = $"{marker} Elm";
        var locationId = await CreateLocationAsync(officer, street);

        // A record of each kind that does not match, so every filter in a body has to narrow the answer.
        await CreateIncidentAsync(officer, "does not match");
        await CreateArrestAsync(officer, await CreatePersonAsync(officer, $"Other{Guid.NewGuid():N}"));
        await CreateLocationAsync(officer, $"Other {Guid.NewGuid():N}");

        var pairs = new (string Get, string Post, object Body)[]
        {
            ($"/api/v1/incidents/search?q={marker}&pageSize=2", "/api/v1/incidents/search", new { q = marker, pageSize = 2 }),
            ($"/api/v1/incidents/search?q={marker}&page=2&pageSize=2", "/api/v1/incidents/search", new { q = marker, page = 2, pageSize = 2 }),
            ($"/api/v1/arrests?suspectContains=q{marker}&sort=suspect", "/api/v1/arrests/search", new { suspectContains = $"q{marker}", sort = "suspect" }),
            ($"/api/v1/names?nameContains=Q{marker}&nameType=Person", "/api/v1/names/search", new { nameContains = $"Q{marker}", nameType = "Person" }),
            ($"/api/v1/locations?addressContains={marker}%20elm&city=plano", "/api/v1/locations/search", new { addressContains = $"{marker} elm", city = "plano" }),
        };
        foreach (var (get, post, body) in pairs)
        {
            var byGet = await JsonAsync(await officer.GetAsync(get));
            var byPost = await JsonAsync(await officer.PostAsync(post, body));
            Assert.Equal(byGet.GetRawText(), byPost.GetRawText());
        }

        // And they found only what matched: the body was read, not ignored.
        var incidentPage = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = marker }));
        Assert.Equal(3, incidentPage.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Equal(Enumerable.Reverse(incidents), incidentPage.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(arrestId, await OnlyIdAsync(await officer.PostAsync("/api/v1/arrests/search", new { suspectContains = $"q{marker}" })));
        Assert.Equal(nameId, await OnlyIdAsync(await officer.PostAsync("/api/v1/names/search", new { nameContains = $"Q{marker}" })));
        Assert.Equal(locationId, await OnlyIdAsync(await officer.PostAsync("/api/v1/locations/search", new { addressContains = street })));

        // Date filters in the body are dates, as in the query string.
        Assert.Equal(arrestId, await OnlyIdAsync(await officer.PostAsync("/api/v1/arrests/search",
            new { suspectContains = $"q{marker}", arrestedFrom = "2026-11-20", arrestedTo = "2026-11-20" })));
        Assert.Equal(0, (await JsonAsync(await officer.PostAsync("/api/v1/arrests/search",
            new { suspectContains = $"q{marker}", arrestedFrom = "2026-11-21" }))).GetProperty("totalCount").GetInt32());

        // The names body also takes the licence number, which the GET never does (1.25 PR 12a): a licence no one holds
        // narrows the answer to nothing.
        Assert.Equal(0, (await JsonAsync(await officer.PostAsync("/api/v1/names/search",
            new { nameContains = $"Q{marker}", driversLicenseNumber = "NO-SUCH-LICENCE" }))).GetProperty("totalCount").GetInt32());

        // Another agency's search is its own, and another jurisdiction's index is its own: the tenant comes from the
        // principal, never from the body.
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var theirs = await JsonAsync(await outsider.PostAsync("/api/v1/incidents/search", new { q = marker }));
        Assert.Equal(0, theirs.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await JsonAsync(await outsider.PostAsync("/api/v1/arrests/search", new { suspectContains = $"q{marker}" })))
            .GetProperty("totalCount").GetInt32());
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        Assert.Equal(0, (await JsonAsync(await elsewhere.PostAsync("/api/v1/names/search", new { nameContains = $"Q{marker}" })))
            .GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await JsonAsync(await elsewhere.PostAsync("/api/v1/locations/search", new { addressContains = street })))
            .GetProperty("totalCount").GetInt32());
    }

    /// <summary>The answers by POST mask an SSN as the GETs do: a name's, and the arrestee's as they were.</summary>
    [Fact]
    public async Task APostSearch_MasksTheSsn_AsTheGetDoes()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var last = $"Masked{Guid.NewGuid():N}";
        var created = await JsonAsync(await officer.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Pat", socialSecurityNumber = "123-45-6789" }), HttpStatusCode.Created);
        var nameId = created.GetProperty("name").GetProperty("id").GetGuid();
        await CreateArrestAsync(officer, nameId);

        var names = await JsonAsync(await officer.PostAsync("/api/v1/names/search", new { nameContains = last }));
        Assert.Equal("***-**-6789", Assert.Single(names.GetProperty("items").EnumerateArray()).GetProperty("socialSecurityNumber").GetString());
        var arrests = await JsonAsync(await officer.PostAsync("/api/v1/arrests/search", new { suspectContains = last }));
        Assert.Equal("***-**-6789", Assert.Single(arrests.GetProperty("items").EnumerateArray())
            .GetProperty("atTimeOfName").GetProperty("socialSecurityNumber").GetString());
        Assert.DoesNotContain("123-45-6789", names.GetRawText() + arrests.GetRawText());
    }

    /// <summary>
    /// A picker that links an arrest or a citation to an incident leaves out the voided and archived ones, which no arrest
    /// or citation is linked to (the conductor's ruling, 1.25 PR 8); the search without the filter still lists them.
    /// </summary>
    [Fact]
    public async Task TheIncidentSearch_CanLeaveOutVoidedAndArchivedIncidents()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var marker = $"pick{Guid.NewGuid():N}"[..16];
        async Task<Guid> OpenedAsync()
        {
            var id = await CreateCompleteIncidentAsync(officer, $"{marker} report");
            await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
            return id;
        }
        var draft = await CreateIncidentAsync(officer, $"{marker} draft");
        var open = await OpenedAsync();
        var voided = await OpenedAsync();
        var archived = await OpenedAsync();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{voided}/void", new { reason = "Duplicate report" }));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{archived}/close"));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{archived}/archive"));

        static IEnumerable<Guid> Ids(JsonElement page) =>
            page.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());
        var all = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = marker }));
        Assert.Equal(new[] { archived, voided, open, draft }.Order(), Ids(all).Order());
        var linkable = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = marker, excludeVoidedAndArchived = true }));
        Assert.Equal(new[] { open, draft }.Order(), Ids(linkable).Order());
        var byGet = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/search?q={marker}&excludeVoidedAndArchived=true"));
        Assert.Equal(linkable.GetRawText(), byGet.GetRawText());
    }

    [Fact]
    public async Task APostSearch_WithNoBodyOrAnEmptyOne_IsTheUnfilteredFirstPage()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        await CreateIncidentAsync(officer, "the only one");

        foreach (var (get, post) in new[]
        {
            ("/api/v1/incidents/search", "/api/v1/incidents/search"),
            ("/api/v1/arrests", "/api/v1/arrests/search"),
            ("/api/v1/names", "/api/v1/names/search"),
            ("/api/v1/locations", "/api/v1/locations/search"),
        })
        {
            var byGet = (await JsonAsync(await officer.GetAsync(get))).GetRawText();
            Assert.Equal(byGet, (await JsonAsync(await officer.PostAsync(post))).GetRawText());
            Assert.Equal(byGet, (await JsonAsync(await officer.PostAsync(post, new { }))).GetRawText());
        }

        // The deleted arrests' form needs the GET's arrest.delete, which a supervisor holds.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        await DeleteArrestAsync(supervisor);
        var deleted = (await JsonAsync(await supervisor.GetAsync("/api/v1/arrests/deleted"))).GetRawText();
        Assert.Equal(deleted, (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search"))).GetRawText());
        Assert.Equal(deleted, (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search", new { }))).GetRawText());

        var newest = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = "  " }));
        Assert.Equal(1, newest.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Equal(ListPaging.DefaultPageSize, newest.GetProperty("page").GetProperty("pageSize").GetInt32());
    }

    [Theory]
    [InlineData("/api/v1/incidents/search", RoleNames.Officer)]
    [InlineData("/api/v1/arrests/search", RoleNames.Officer)]
    [InlineData("/api/v1/arrests/deleted/search", RoleNames.Supervisor)]
    [InlineData("/api/v1/names/search", RoleNames.Officer)]
    [InlineData("/api/v1/locations/search", RoleNames.Officer)]
    public async Task APostSearch_KeepsThePageLimit_AndNeedsTheAntiforgeryToken(string path, string role)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(role));

        var tooBig = await Problem.ReadAsync(await officer.PostAsync(path, new { pageSize = ListPaging.MaxPageSize + 1 }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(tooBig));
        Assert.True(tooBig.GetProperty("errors").TryGetProperty("PageSize", out _), tooBig.GetRawText());

        var forged = await officer.SendAsync(HttpMethod.Post, path, new { pageSize = 1 }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(forged, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task APostSearch_NeedsTheGetsPermission()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer)
                .Where(p => p is not (Permissions.IncidentRead or Permissions.ArrestRead or Permissions.NameRead or Permissions.LocationRead)).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        foreach (var path in new[] { "/api/v1/incidents/search", "/api/v1/arrests/search", "/api/v1/arrests/deleted/search", "/api/v1/names/search", "/api/v1/locations/search" })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.PostAsync(path, new { }), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesEachPostSearch_WithTheGetsParametersAsItsBody()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");

        foreach (var (path, schema) in new[]
        {
            ("/api/v1/incidents/search", "IncidentSearchParameters"),
            ("/api/v1/arrests/search", "ArrestListParameters"),
            ("/api/v1/arrests/deleted/search", "ArrestListParameters"),
            ("/api/v1/names/search", "NameSearchRequest"),
            ("/api/v1/locations/search", "LocationListParameters"),
        })
        {
            var post = paths.GetProperty(path).GetProperty("post");
            var body = post.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetRawText();
            Assert.Contains($"#/components/schemas/{schema}", body);
            Assert.True(post.GetProperty("responses").GetProperty("200").TryGetProperty("content", out _), path);
        }

        // The GETs stay, for links and filters that carry no typed text.
        Assert.True(paths.GetProperty("/api/v1/incidents/search").TryGetProperty("get", out _));
    }

    /// <summary>
    /// 1.25 PR 15: a person who types the number they were given gets that record first, however many newer incidents
    /// contain the digits: an exact record, incident, CFS or local number, then the numbers that start with it, then the
    /// rest, each newest first. The page's totalCount says how many matched in all.
    /// </summary>
    [Fact]
    public async Task TheIncidentSearch_PutsAnExactNumberFirst_ThenNumbersStartingWithIt()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var number = Random.Shared.Next(1_000_000, 9_999_999).ToString();
        var exact = await CreateIncidentAsync(officer, "The one asked for", cfsNum: number);
        var starting = new List<Guid>();
        for (var i = 0; i < 6; i++)
            starting.Add(await CreateIncidentAsync(officer, "Starts with it", cfsNum: $"{number}{i}"));
        var containing = new List<Guid>();
        for (var i = 0; i < 6; i++)
            containing.Add(await CreateIncidentAsync(officer, "Contains it", cfsNum: $"{i}{number}"));

        // Ten to a page, as the pickers ask: the exact one, created first, would be last of thirteen newest first.
        var page = (await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = number, pageSize = 10 }))).GetProperty("page");
        var ids = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        Assert.Equal(13, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(10, ids.Count);
        Assert.Equal(exact, ids[0]);
        Assert.Equal(Enumerable.Reverse(starting), ids.Skip(1).Take(6));
        Assert.Equal(Enumerable.Reverse(containing).Take(3), ids.Skip(7));
    }

    /// <summary>
    /// 1.25 PR 15 with the Audit track's #295: an SSN typed into any search box, with or without separators, reaches
    /// neither the URL (by POST) nor the audit row (by GET or POST), whose criteria keep the typed text with each
    /// SSN-shaped run replaced (<c>AuditMask.FreeText</c>). The searches are still recorded.
    /// </summary>
    [Fact]
    public async Task AnSsnTypedIntoASearch_IsNotInTheAuditRow_ByGetOrPost()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        foreach (var ssn in new[] { "123-45-6789", "123456789" })
        {
            var escaped = Uri.EscapeDataString(ssn);
            await JsonAsync(await officer.GetAsync($"/api/v1/incidents/search?q={escaped}"));
            await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = ssn }));
            await JsonAsync(await officer.GetAsync($"/api/v1/arrests?suspectContains={escaped}"));
            await JsonAsync(await officer.PostAsync("/api/v1/arrests/search", new { suspectContains = ssn }));
            await JsonAsync(await officer.GetAsync($"/api/v1/names?nameContains={escaped}"));
            await JsonAsync(await officer.PostAsync("/api/v1/names/search", new { nameContains = ssn }));
            await JsonAsync(await officer.GetAsync($"/api/v1/locations?addressContains={escaped}"));
            await JsonAsync(await officer.PostAsync("/api/v1/locations/search", new { addressContains = ssn }));
        }

        // Each search is a row of its own (4); a list's GET and POST with the same criteria within ten seconds share one,
        // as the audit coalesces an identical read (3 lists, 2 terms: 6).
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.True(rows.Count >= 10, $"Expected a row for each search and each list, found {rows.Count}.");
        foreach (var row in rows)
        {
            var text = $"{row.Message} {row.Payload}";
            Assert.DoesNotContain("123-45-6789", text);
            Assert.DoesNotContain("123456789", text);
        }

        // The criteria are recorded, with the typed text masked rather than left out.
        Assert.Contains(rows, r => r.Payload.Contains("SuspectContains") && r.Payload.Contains("SSN", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rows, r => r.Payload.Contains("Term") && r.Payload.Contains("SSN", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<Guid> OnlyIdAsync(HttpResponseMessage response) =>
        Assert.Single((await JsonAsync(response)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();

    /// <summary>A draft arrest of a new person, deleted, so the deleted arrests' answer has a row.</summary>
    private static async Task DeleteArrestAsync(ApiClient supervisor) =>
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{await CreateArrestAsync(supervisor)}")).StatusCode);
}
