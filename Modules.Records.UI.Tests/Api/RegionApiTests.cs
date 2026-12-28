using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The region's own settings through the HTTP API (<c>/api/v1/region/settings</c>, roadmap 3.11 PR 5), over the real host:
/// a jurisdiction admin (an Admin with no agency of their own) sets, locks, previews and takes away what every agency of
/// their region starts from; an agency's own Admin is refused all of it; another region is never reached. What a value and
/// a lock do to each layer is <c>RegionSettingCommandTests</c>' to show.
/// </summary>
public sealed class RegionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/region/settings";
    private const string Save = ConfigurationKeys.HotkeySave;
    private const string Idle = ConfigurationKeys.SessionIdleLockMinutes;

    private sealed record Region(Guid Jurisdiction, Guid AgencyA, Guid AgencyB, TestAccount Admin);

    /// <summary>A region of its own per test, with two agencies, so no test meets another's value or lock.</summary>
    private async Task<Region> NewRegionAsync()
    {
        var region = new Region(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null!);
        await host.EnsureAgencyAsync(region.AgencyA, region.Jurisdiction, "Alder Police", "ALD");
        await host.EnsureAgencyAsync(region.AgencyB, region.Jurisdiction, "Birch Police", "BIR");
        return region with { Admin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty, jurisdictionId: region.Jurisdiction) };
    }

    private static object Body(string? value, bool? locked) => new { value, locked };

    private static async Task<JsonElement> SettingAsync(ApiClient client, string key) =>
        (await JsonAsync(await client.GetAsync(Route))).EnumerateArray().Single(s => s.GetProperty("key").GetString() == key);

    private static string? Text(JsonElement e, string property) => e.GetProperty(property).GetString();

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response) =>
        (await Problem.ReadAsync(response, HttpStatusCode.BadRequest)).GetProperty("errors");

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Command)]
    [InlineData(RoleNames.Auditor)]
    public async Task An_agencys_own_people_are_refused_whatever_their_role(string role)
    {
        var region = await NewRegionAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, region.AgencyA, jurisdictionId: region.Jurisdiction));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync($"{Route}/{Save}", Body("Alt+G", true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Route}/{Save}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Route}/{Save}/preview", Body("Alt+G", true))).StatusCode);

        // Nothing of it was done, and the agency's own Admin still changes their own agency's.
        using var regionAdmin = await host.SignedInAsync(region.Admin);
        Assert.Equal(JsonValueKind.Null, (await SettingAsync(regionAdmin, Save)).GetProperty("value").ValueKind);
        var own = await client.PutAsync($"/api/v1/configuration/settings/{Save}", new { value = "Alt+J" });
        Assert.Equal(role == RoleNames.Admin ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden, own.StatusCode);
    }

    [Fact]
    public async Task A_jurisdiction_admin_sets_locks_and_takes_away_what_every_agency_of_the_region_has()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, region.AgencyB, jurisdictionId: region.Jurisdiction));
        using var elsewhere = await host.SignedInAsync((await NewRegionAsync()).Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Route}/{Save}", Body("alt+g", true))).StatusCode);

        var save = await SettingAsync(admin, Save);
        Assert.Equal(("Alt+G", true, "Fixed"), (Text(save, "value"), save.GetProperty("locked").GetBoolean(), Text(save, "lockMeans")));
        Assert.Equal(["Alder Police", "Birch Police"], save.GetProperty("agencies").EnumerateArray().Select(a => Text(a, "name")));
        Assert.All(save.GetProperty("agencies").EnumerateArray(), a => Assert.Equal("Inherited", Text(a, "use")));
        Assert.Equal("Alt+G", (await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("hotkeys").GetProperty("save").GetString());
        Assert.Equal(JsonValueKind.Null, (await SettingAsync(elsewhere, Save)).GetProperty("value").ValueKind);

        // An agency's Admin is told of the lock on their own settings, under the field that carries the value.
        using var agencyAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, region.AgencyB, jurisdictionId: region.Jurisdiction));
        var locked = await RefusedAsync(await agencyAdmin.PutAsync($"/api/v1/configuration/settings/{Save}", new { value = "Alt+J" }));
        Assert.Contains("locked", locked.GetProperty("Value")[0].GetString(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route}/{Save}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route}/{Save}")).StatusCode); // nothing left: still done
        Assert.Equal("Alt+S", (await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("hotkeys").GetProperty("save").GetString());

        // One row each for the change and the reset, for both agencies to read (no agency of its own), and none for the empty reset.
        var rows = (await host.AuditRowsOfAsync(region.Admin.UserId)).Where(r => r.EventType == "RegionSettingChanged").ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.AgencyId is null || r.AgencyId == Guid.Empty));
    }

    [Fact]
    public async Task A_preview_names_the_agencies_a_lock_would_reach_and_changes_nothing()
    {
        var region = await NewRegionAsync();
        await host.SetAgencySettingAsync(region.AgencyB, Idle, "25", region.Jurisdiction);
        using var admin = await host.SignedInAsync(region.Admin);

        var effect = await JsonAsync(await admin.PostAsync($"{Route}/{Idle}/preview", Body("15", true)));
        Assert.Equal(["Birch Police"], effect.GetProperty("ownValueStops").EnumerateArray().Select(n => n.GetString()));
        Assert.Empty(effect.GetProperty("ownValueResumes").EnumerateArray());

        var idle = await SettingAsync(admin, Idle);
        Assert.Equal((JsonValueKind.Null, "Limit", "Lower"), (idle.GetProperty("value").ValueKind, Text(idle, "lockMeans"), Text(idle, "stricter")));
        // Which agencies have a value of their own, never what it is.
        Assert.Equal(["Inherited", "Own"], idle.GetProperty("agencies").EnumerateArray().Select(a => Text(a, "use")));
        Assert.DoesNotContain("\"25\"", idle.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// What the region decides is told to whoever sets an agency up, goes with an agency's exported file, and holds against
    /// a file imported into another of its agencies (D17).
    /// </summary>
    [Fact]
    public async Task Setup_and_an_agencys_file_say_what_the_region_gives_and_an_import_keeps_to_its_lock()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Route}/{Idle}", Body("15", true))).StatusCode);

        var given = Assert.Single((await JsonAsync(await admin.GetAsync("/api/v1/agencies/setup-defaults"))).GetProperty("fromRegion").EnumerateArray());
        Assert.Equal((Idle, "Limit", false), (Text(given, "key"), Text(given, "lock"), given.GetProperty("regionOnly").GetBoolean()));

        using var a = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, region.AgencyA, jurisdictionId: region.Jurisdiction));
        using var b = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, region.AgencyB, jurisdictionId: region.Jurisdiction));
        var document = JsonNode.Parse((await JsonAsync(await a.GetAsync("/api/v1/configuration/export"))).GetRawText())!;
        var inherited = Assert.Single(document["inherited"]!.AsArray())!;
        Assert.Equal((Idle, "15", true), ((string?)inherited["key"], (string?)inherited["value"], (bool?)inherited["locked"]));

        document["settings"]!.AsArray().Add(new JsonObject { ["key"] = Idle, ["value"] = "25" });
        document["settings"]!.AsArray().Add(new JsonObject { ["key"] = ConfigurationKeys.CaseStalledAfterDays, ["value"] = "21" });
        var preview = await JsonAsync(await b.PostAsync("/api/v1/configuration/import/preview", new { document }));
        var row = preview.GetProperty("rows").EnumerateArray().Single(r => Text(r, "key") == Idle);
        Assert.Equal(("Skipped", "15"), (Text(row, "kind"), Text(row, "regionValue")));
        Assert.Contains("region", Text(row, "reason"), StringComparison.OrdinalIgnoreCase);

        await JsonAsync(await b.PostAsync("/api/v1/configuration/import", new { document, baseFingerprint = Text(preview, "baseFingerprint") }));
        var settings = (await JsonAsync(await b.GetAsync("/api/v1/configuration/settings"))).GetProperty("areas").EnumerateArray()
            .SelectMany(area => area.GetProperty("settings").EnumerateArray()).ToDictionary(x => Text(x, "key")!);
        Assert.Equal("21", Text(settings[ConfigurationKeys.CaseStalledAfterDays], "storedValue"));
        Assert.Equal((null, "15"), (Text(settings[Idle], "storedValue"), Text(settings[Idle], "effectiveValue")));
    }

    [Fact]
    public async Task What_the_rules_refuse_is_a_400_under_its_field()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);

        Assert.Contains("reserved by the browser",
            (await RefusedAsync(await admin.PutAsync($"{Route}/{Save}", Body("Ctrl+S", false)))).GetProperty("Value")[0].GetString(), StringComparison.Ordinal);
        Assert.True((await RefusedAsync(await admin.PutAsync($"{Route}/{Save}", Body("Alt+G", null)))).TryGetProperty("Locked", out _));
        Assert.True((await RefusedAsync(await admin.PutAsync($"{Route}/{Save}", Body(null, true)))).TryGetProperty("Value", out _));
        foreach (var key in new[] { ConfigurationKeys.AgencyState, "NoSuchSetting" })
        {
            Assert.True((await RefusedAsync(await admin.PutAsync($"{Route}/{key}", Body("TX", false)))).TryGetProperty("Key", out _), key);
            Assert.True((await RefusedAsync(await admin.DeleteAsync($"{Route}/{key}"))).TryGetProperty("Key", out _), key);
            Assert.True((await RefusedAsync(await admin.PostAsync($"{Route}/{key}/preview", Body(null, null)))).TryGetProperty("Key", out _), key);
        }
        // Each change was refused whole, and the refusals say so in the log without a change row.
        Assert.DoesNotContain(await host.AuditRowsOfAsync(region.Admin.UserId), r => r.EventType == "RegionSettingChanged");
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);

        foreach (var (method, route) in new[] { (HttpMethod.Put, $"{Route}/{Save}"), (HttpMethod.Delete, $"{Route}/{Save}"), (HttpMethod.Post, $"{Route}/{Save}/preview") })
        {
            var response = await admin.SendAsync(method, route, method == HttpMethod.Delete ? null : Body("Alt+G", true), withToken: false);
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        }
    }
}
