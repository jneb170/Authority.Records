using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 15: what a person types into a search box never has to travel in a URL, where proxy logs, browser history and
/// Referer headers keep it. The incident search and the arrest, name and location lists each have a POST form that takes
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

        // And they found what this test made: the body was read, not ignored.
        var incidentPage = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = marker }));
        Assert.Equal(Enumerable.Reverse(incidents), incidentPage.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(arrestId, await OnlyIdAsync(await officer.PostAsync("/api/v1/arrests/search", new { suspectContains = $"q{marker}" })));
        Assert.Equal(nameId, await OnlyIdAsync(await officer.PostAsync("/api/v1/names/search", new { nameContains = $"Q{marker}" })));
        Assert.Equal(locationId, await OnlyIdAsync(await officer.PostAsync("/api/v1/locations/search", new { addressContains = street })));

        // Date filters in the body are dates, as in the query string.
        Assert.Equal(arrestId, await OnlyIdAsync(await officer.PostAsync("/api/v1/arrests/search",
            new { suspectContains = $"q{marker}", arrestedFrom = "2026-11-20", arrestedTo = "2026-11-20" })));
        Assert.Equal(0, (await JsonAsync(await officer.PostAsync("/api/v1/arrests/search",
            new { suspectContains = $"q{marker}", arrestedFrom = "2026-11-21" }))).GetProperty("totalCount").GetInt32());

        // Another agency's search is its own: the tenant comes from the principal, never from the body.
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var theirs = await JsonAsync(await outsider.PostAsync("/api/v1/incidents/search", new { q = marker }));
        Assert.Equal(0, theirs.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await JsonAsync(await outsider.PostAsync("/api/v1/arrests/search", new { suspectContains = $"q{marker}" })))
            .GetProperty("totalCount").GetInt32());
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

        var newest = await JsonAsync(await officer.PostAsync("/api/v1/incidents/search", new { q = "  " }));
        Assert.Equal(1, newest.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Equal(ListPaging.DefaultPageSize, newest.GetProperty("page").GetProperty("pageSize").GetInt32());
    }

    [Theory]
    [InlineData("/api/v1/incidents/search")]
    [InlineData("/api/v1/arrests/search")]
    [InlineData("/api/v1/names/search")]
    [InlineData("/api/v1/locations/search")]
    public async Task APostSearch_KeepsThePageLimit_AndNeedsTheAntiforgeryToken(string path)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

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

        foreach (var path in new[] { "/api/v1/incidents/search", "/api/v1/arrests/search", "/api/v1/names/search", "/api/v1/locations/search" })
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
            ("/api/v1/names/search", "NameListParameters"),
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

    private static async Task<Guid> OnlyIdAsync(HttpResponseMessage response) =>
        Assert.Single((await JsonAsync(response)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
}
