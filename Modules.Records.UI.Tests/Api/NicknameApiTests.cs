using System.Net;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The nickname table and the read-model rebuild through the HTTP API (roadmap 1.25 PR 14, slice G), over the real host:
/// a page of pairs, adding a local pair, switching it off and on, and the rebuild, each under its admin permission and
/// audited; loading the standard list is not offered.
/// </summary>
public sealed class NicknameApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/admin/nicknames";

    [Fact]
    public async Task ALocalPair_IsAdded_Listed_SwitchedOffAndOn_AndAudited()
    {
        var account = await host.CreateUserAsync(RoleNames.Admin);
        using var admin = await host.SignedInAsync(account);
        // Letters only: name matching keys ignore digits, so a GUID's digits would not keep two tests' pairs apart.
        var given = "Given" + new string(Guid.NewGuid().ToString("N")[..12].Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))).ToArray());

        var id = (await JsonAsync(await admin.PostAsync(Route, new { givenName = given, nickname = "Gigi" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var page = await JsonAsync(await admin.GetAsync($"{Route}?search={given}"));
        var pair = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(id, pair.GetProperty("id").GetGuid());
        Assert.True(pair.GetProperty("isActive").GetBoolean());
        Assert.False(pair.GetProperty("isStandard").GetBoolean());
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());

        // The same pair again is refused, not added twice.
        Assert.Equal("nickname.duplicate", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync(Route, new { givenName = given, nickname = "Gigi" }), (HttpStatusCode)422)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Route}/{id}/deactivate")).StatusCode);
        Assert.Empty((await JsonAsync(await admin.GetAsync($"{Route}?search={given}&includeInactive=false"))).GetProperty("items").EnumerateArray());
        Assert.False(Assert.Single((await JsonAsync(await admin.GetAsync($"{Route}?search={given}"))).GetProperty("items").EnumerateArray())
            .GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Route}/{id}/activate")).StatusCode);

        var missing = await Problem.ReadAsync(await admin.PostAsync($"{Route}/{Guid.NewGuid()}/deactivate"), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(missing));

        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.RequestName == "GetNicknamesQuery" && r.Source == AuditSources.Api && r.Outcome == AuditOutcomes.Succeeded);
        // A change is in the trail by its change rows, which stand for the request's own row (D5).
        var changes = rows.Where(r => r.AggregateId == id && r.Category == "Change").ToList();
        Assert.True(changes.Count >= 3, string.Join(", ", changes.Select(r => r.ActionType)));
        Assert.All(changes, r => Assert.Equal(AuditSources.Api, r.Source));
        var probe = Assert.Single(rows, r => r.RequestName == "SetNicknameActiveCommand" && r.Outcome == AuditOutcomes.NotFound);
        Assert.Equal(changes[0].RecordType, probe.RecordType); // named as its change rows name a pair
    }

    [Fact]
    public async Task Paging_AndWidths_AreTheQuerysOwn()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var tooMany = await Problem.ReadAsync(await admin.GetAsync($"{Route}?pageSize=201"), HttpStatusCode.BadRequest);
        Assert.True(tooMany.GetProperty("errors").TryGetProperty("Take", out _), tooMany.GetRawText());
        var farPage = await Problem.ReadAsync(await admin.GetAsync($"{Route}?page={int.MaxValue}&pageSize=200"), HttpStatusCode.BadRequest);
        Assert.True(farPage.GetProperty("errors").TryGetProperty("Skip", out _), farPage.GetRawText());
        var longSearch = await Problem.ReadAsync(await admin.GetAsync($"{Route}?search={new string('a', 51)}"), HttpStatusCode.BadRequest);
        Assert.True(longSearch.GetProperty("errors").TryGetProperty("Search", out _), longSearch.GetRawText());
        var longName = await Problem.ReadAsync(await admin.PostAsync(Route, new { givenName = new string('a', 200), nickname = "A" }), HttpStatusCode.BadRequest);
        Assert.True(longName.GetProperty("errors").TryGetProperty("GivenName", out _), longName.GetRawText());
    }

    [Fact]
    public async Task AnOfficer_IsForbidden_TheStandardListIsNotOffered_AndAChange_NeedsTheToken()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        await Problem.ReadAsync(await officer.GetAsync(Route), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync(Route, new { givenName = "Robert", nickname = "Bobby" }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{Route}/{Guid.NewGuid()}/deactivate"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/admin/read-models/rebuild"), HttpStatusCode.Forbidden);
        Assert.Contains(await host.AuditRowsForAsync(officerAccount.UserId),
            r => r.RequestName == "RebuildReadModelsCommand" && r.Outcome == AuditOutcomes.Denied);

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        // Loading the standard list needs only name.read (the person search loads it), so it has no route.
        Assert.Contains((await admin.PostAsync($"{Route}/standard")).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Post, Route, new { givenName = "Robert", nickname = "Bobby" }, withToken: false), HttpStatusCode.BadRequest)));

        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync(Route), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnAdministrator_RebuildsTheReadModels()
    {
        // A jurisdiction of its own: a rebuild is held per jurisdiction across every test host in the process, and other classes
        // rebuild the default one, which answered this one 409 read-models.rebuild.running when they ran beside it.
        var account = await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var admin = await host.SignedInAsync(account);

        var result = await JsonAsync(await admin.PostAsync("/api/v1/admin/read-models/rebuild"));
        Assert.True(result.TryGetProperty("namesRebuilt", out _), result.GetRawText());
        Assert.Contains(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "RebuildReadModelsCommand" && r.Source == AuditSources.Api && r.Outcome == AuditOutcomes.Succeeded);
    }
}
