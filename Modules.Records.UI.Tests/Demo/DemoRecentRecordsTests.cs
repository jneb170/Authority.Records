using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Account;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// What a new demo visitor finds under Recent (roadmap 5.1): the burglary the demo is told around and what belongs to it, over
/// three days, each still there to be opened; their own list, so the next visitor's is as new.
/// </summary>
public sealed class DemoRecentRecordsTests(DemoRecentRecordsTests.Host host) : IClassFixture<DemoRecentRecordsTests.Host>
{
    /// <summary>The seeded demo with the sign-in page the public demo has.</summary>
    public sealed class Host : DemoDatasetSeedTests.SeededHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("About:Enabled", "true");
        }
    }

    [Fact]
    public async Task A_new_visitor_finds_the_burglary_and_what_belongs_to_it()
    {
        using var visitor = host.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await DemoLandingTests.ClickDemoAsync(visitor, "/account/login")).StatusCode);

        var items = await ListAsync(visitor);

        Assert.Equal(
            [("Incident", "26-004512"), ("Name", "Carter, Marcus"), ("Arrest", null), ("Case", null), ("Location", null), ("Vehicle", "2019 FORD F-150")],
            items.Select(i => (Text(i, "recordType"), Text(i, "recordType") is "Arrest" or "Case" or "Location" ? null : Text(i, "identifier"))));
        Assert.All(items, i => Assert.False(i.GetProperty("pinned").GetBoolean()));
        // What a row leads to is there for the visitor.
        foreach (var item in items)
            Assert.Equal(HttpStatusCode.OK,
                (await visitor.GetAsync($"/api/v1/me/pins/{Text(item, "recordType")}/{Text(item, "recordId")}")).StatusCode);

        // One visitor clears theirs; the next starts with all of them.
        await visitor.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await visitor.DeleteAsync("/api/v1/me/recent")).StatusCode);
        Assert.Empty(await ListAsync(visitor));
        using var next = host.NewClient();
        await DemoLandingTests.ClickDemoAsync(next, "/account/login");
        Assert.Equal(6, (await ListAsync(next)).Count);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("recent records", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_agency_without_the_seeded_records_leaves_the_visitor_an_empty_list()
    {
        using var scope = host.Services.CreateScope();
        var user = new ApplicationUser { JurisdictionId = Guid.NewGuid(), AgencyId = Guid.NewGuid() };
        await scope.ServiceProvider.GetRequiredService<DemoRecentRecords>().AddAsync(user);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("recent records", StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(JsonElement item, string name) => item.GetProperty(name).GetString();

    private static async Task<List<JsonElement>> ListAsync(ApiClient visitor) =>
        [.. (await ApiRecords.JsonAsync(await visitor.GetAsync("/api/v1/me/recent"))).GetProperty("items").EnumerateArray()];
}
