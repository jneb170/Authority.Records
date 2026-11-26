using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Names and locations by record number, deleted and restored through the HTTP API (roadmap 1.25, slice A), and the
/// picklist lookups the record pages read. The indices are shared by the jurisdiction's agencies, so another
/// jurisdiction's record is a 404.
/// </summary>
public sealed class IndexRecordLifecycleApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Theory]
    [InlineData("names")]
    [InlineData("locations")]
    public async Task Supervisor_DeletesAndRestores_ByRecordNumberFindsIt(string area)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = area == "names" ? await CreatePersonAsync(officer) : await CreateLocationAsync(officer);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/{area}/{id}"))).GetProperty("recordNumber").GetInt64();

        Assert.Equal(id, (await JsonAsync(await officer.GetAsync($"/api/v1/{area}/by-number/{recordNumber}"))).GetProperty("id").GetGuid());

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"/api/v1/{area}/{id}"), HttpStatusCode.Forbidden)));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/{area}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/{area}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/{area}/by-number/{recordNumber}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/{area}/{id}/restore")).StatusCode);
        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/{area}/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/{area}/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("names")]
    [InlineData("locations")]
    public async Task Delete_WhileAnotherUserEditsTheRecord_Is409NamingThem(string area)
    {
        // The pages offer Delete only to the user editing the record.
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var id = area == "names" ? await CreatePersonAsync(holder) : await CreateLocationAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/{area}/{id}/lock")).StatusCode);

        var problem = await Problem.ReadAsync(await supervisor.DeleteAsync($"/api/v1/{area}/{id}"), HttpStatusCode.Conflict);

        Assert.Equal("record.locked", Problem.Code(problem));
        Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await holder.GetAsync($"/api/v1/{area}/{id}")).StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheIndexAndLookupRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var area in new[] { "names", "locations" })
        {
            Assert.True(paths.TryGetProperty($"/api/v1/{area}/by-number/{{recordNumber}}", out _), area);
            Assert.True(paths.TryGetProperty($"/api/v1/{area}/{{id}}/restore", out _), area);
            Assert.True(paths.GetProperty($"/api/v1/{area}/{{id}}").TryGetProperty("delete", out _), area);
        }
        Assert.True(paths.TryGetProperty("/api/v1/picklists/{type}/setting", out _));
        Assert.True(paths.TryGetProperty("/api/v1/picklist-items", out _));
    }

    [Fact]
    public async Task ARestoredName_StillHasItsSsnMasked()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var created = await JsonAsync(await officer.PostAsync("/api/v1/names", new
        {
            nameType = "Person",
            lastOrBusinessName = $"Masked{Guid.NewGuid():N}",
            firstName = "Robin",
            socialSecurityNumber = "512-66-7393",
        }), HttpStatusCode.Created);
        var id = created.GetProperty("name").GetProperty("id").GetGuid();
        var recordNumber = created.GetProperty("recordNumber").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/names/{id}")).StatusCode);
        var restored = await supervisor.PostAsync($"/api/v1/names/{id}/restore");
        var byNumber = await officer.GetAsync($"/api/v1/names/by-number/{recordNumber}");

        foreach (var response in new[] { restored, byNumber })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("512-66-7393", text);
            Assert.Equal("***-**-7393", JsonDocument.Parse(text).RootElement.GetProperty("socialSecurityNumber").GetString());
        }
    }

    [Theory]
    [InlineData("names")]
    [InlineData("locations")]
    public async Task AnotherJurisdictionsRecord_IsNotFound(string area)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        var id = area == "names" ? await CreatePersonAsync(officer) : await CreateLocationAsync(officer);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/{area}/{id}"))).GetProperty("recordNumber").GetInt64();

        foreach (var response in new[]
        {
            await outsider.GetAsync($"/api/v1/{area}/by-number/{recordNumber}"),
            await outsider.DeleteAsync($"/api/v1/{area}/{id}"),
            await outsider.PostAsync($"/api/v1/{area}/{id}/restore"),
            await outsider.PostAsync($"/api/v1/{area}/{id}/lock/take-over", new { reason = "Not mine" }),
        })
        {
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
        }

        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/{area}/{id}")).StatusCode);
    }

    [Fact]
    public async Task PicklistLookups_ServeLabelsByIdAndTheRequiredSetting()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var types = await JsonAsync(await client.GetAsync("/api/v1/picklists"));
        var type = types.EnumerateArray().Select(t => t.GetString()!).First();
        var items = (await JsonAsync(await client.GetAsync($"/api/v1/picklists/{Uri.EscapeDataString(type)}"))).EnumerateArray().Take(2).ToList();
        Assert.NotEmpty(items);

        var unknown = Guid.NewGuid();
        var query = string.Join("&", items.Select(i => $"ids={i.GetProperty("id").GetGuid()}").Append($"ids={unknown}"));
        var labels = await JsonAsync(await client.GetAsync($"/api/v1/picklist-items?{query}"));

        foreach (var item in items)
            Assert.Equal(item.GetProperty("label").GetString(), labels.GetProperty(item.GetProperty("id").GetGuid().ToString()).GetString());
        Assert.False(labels.TryGetProperty(unknown.ToString(), out _));
        Assert.Empty((await JsonAsync(await client.GetAsync("/api/v1/picklist-items"))).EnumerateObject());

        var setting = await JsonAsync(await client.GetAsync($"/api/v1/picklists/{Uri.EscapeDataString(type)}/setting"));
        Assert.Equal(type, setting.GetProperty("picklistType").GetString());
        Assert.False(setting.GetProperty("isRequired").GetBoolean()); // nothing set: not required
    }
}
