using System.Net;
using System.Text.Json;
using Modules.Records.UI.Tests.Api;
using static Modules.Records.Domain.Entities.WorkNoticeKinds;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// What a new demo visitor finds in the notifications and the to-do list on Home (roadmap 4.4): two of each for the role they chose, every
/// notification about a seeded record that stands as it is told, and theirs alone.
/// </summary>
public sealed class DemoHomeListsTests(DemoRecentRecordsTests.Host host) : IClassFixture<DemoRecentRecordsTests.Host>
{
    [Theory]
    [InlineData("supervisor", BackForReview, "26-004593", TaskDone, "26-004588")]
    [InlineData("patrol", Approved, "26-004588", Approved, "26-004512")]
    [InlineData("records", TaskDone, "26-004588", Approved, "26-004466")]
    public async Task A_new_visitor_finds_two_of_each_for_their_role(string role, string first, string firstReport, string second, string secondReport)
    {
        using var visitor = host.NewClient();
        await DemoRoleTests.EnterAsync(visitor, role);

        var notices = await ItemsAsync(visitor, "/api/v1/me/notices");
        Assert.Equal([(first, firstReport), (second, secondReport)], notices.Select(n => (Text(n, "kind"), Text(n, "identifier"))));
        Assert.All(notices, n => Assert.False(string.IsNullOrWhiteSpace(Text(n, "byName"))));
        foreach (var notice in notices)
        {
            var url = Text(notice, "recordType") == "Case" ? "cases" : "incidents";
            var record = await visitor.GetAsync($"/api/v1/{url}/{Text(notice, "recordId")}");
            Assert.Equal(HttpStatusCode.OK, record.StatusCode);
        }
        Assert.Equal(2, (await ItemsAsync(visitor, "/api/v1/me/to-dos")).Count);

        // One visitor clears theirs; the next starts with both.
        await visitor.RefreshAntiforgeryTokenAsync();
        var newest = Uri.EscapeDataString(Text(notices[0], "happenedAtUtc")!);
        Assert.Equal(HttpStatusCode.NoContent, (await visitor.DeleteAsync($"/api/v1/me/notices?upTo={newest}")).StatusCode);
        Assert.Empty(await ItemsAsync(visitor, "/api/v1/me/notices"));
        using var next = host.NewClient();
        await DemoRoleTests.EnterAsync(next, role);
        Assert.Equal(2, (await ItemsAsync(next, "/api/v1/me/notices")).Count);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("notifications", StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(JsonElement item, string name) => item.GetProperty(name).GetString();

    private static async Task<List<JsonElement>> ItemsAsync(ApiClient visitor, string url) =>
        [.. (await ApiRecords.JsonAsync(await visitor.GetAsync(url))).GetProperty("items").EnumerateArray()];
}
