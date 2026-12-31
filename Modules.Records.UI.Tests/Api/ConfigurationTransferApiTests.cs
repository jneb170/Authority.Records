using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Export and import of an agency's configuration through the HTTP API (roadmap 1.26), over the real host: a file from one
/// agency imported into another, the refusals, and that the target is always the caller's own agency.
/// </summary>
public sealed class ConfigurationTransferApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static string? Effective(JsonElement view, string key) =>
        view.GetProperty("areas").EnumerateArray()
            .SelectMany(a => a.GetProperty("settings").EnumerateArray())
            .Single(s => s.GetProperty("key").GetString() == key)
            .GetProperty("effectiveValue").GetString();

    [Fact]
    public async Task AFileExportedFromOneAgency_ImportsIntoAnother()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        using var a = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, source));
        using var b = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, target));
        Assert.Equal(HttpStatusCode.NoContent,
            (await a.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}", new { value = "21" })).StatusCode);

        var export = await a.GetAsync("/api/v1/configuration/export");
        Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
        var document = await ReadAsync(export);
        Assert.Equal("authority-records.agency-configuration", document.GetProperty("format").GetString());
        var keys = document.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList();
        Assert.Contains(ConfigurationKeys.CaseStalledAfterDays, keys);
        Assert.Contains(ConfigurationKeys.AgencyState, keys); // required: always exported
        // An administrator holds admin.picklists, admin.roles and admin.charges, so the file carries the sections they allow.
        var sections = document.GetProperty("sections").EnumerateArray().Select(s => s.GetString()).ToList();
        Assert.Equal(["settings", "picklists", "roles", "chargeSearch", "entryTypes"], sections);

        var preview = await ReadAsync(await b.PostAsync("/api/v1/configuration/import/preview", new { document }));
        Assert.True(preview.GetProperty("canImport").GetBoolean());
        var row = preview.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("key").GetString() == ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal("Add", row.GetProperty("kind").GetString());

        var result = await ReadAsync(await b.PostAsync("/api/v1/configuration/import", new
        {
            document,
            baseFingerprint = preview.GetProperty("baseFingerprint").GetString(),
        }));
        Assert.True(result.GetProperty("added").GetInt32() >= 1);
        Assert.Equal("21", Effective(await ReadAsync(await b.GetAsync("/api/v1/configuration/settings")), ConfigurationKeys.CaseStalledAfterDays));

        // The same preview again is stale: the agency changed since.
        var stale = await Problem.ReadAsync(await b.PostAsync("/api/v1/configuration/import", new
        {
            document,
            baseFingerprint = preview.GetProperty("baseFingerprint").GetString(),
        }), HttpStatusCode.Conflict);
        Assert.Equal("configuration-changed", Problem.Code(stale));

        // The source agency is untouched, and the file's source never chose the target.
        Assert.Equal("21", Effective(await ReadAsync(await a.GetAsync("/api/v1/configuration/settings")), ConfigurationKeys.CaseStalledAfterDays));
    }

    [Fact]
    public async Task ARoleAnAgencyMade_TravelsByItsName_WithTheSettingThatNamesIt()
    {
        // Roadmap 1.3R, R16 and R17.
        using var a = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        using var b = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var takeover = $"/api/v1/configuration/settings/{ConfigurationKeys.LockTakeoverRoles}";
        var made = await ApiRecords.JsonAsync(await a.PostAsync("/api/v1/roles", new { name = "Reserve officer", copyFrom = RoleNames.Officer, grants = ApiRecords.OfficerGrantsOfAdmin }), HttpStatusCode.Created);
        var key = made.GetProperty("role").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await a.PutAsync(takeover, new { value = "Reserve officer" })).StatusCode);
        var setting = (await ReadAsync(await a.GetAsync("/api/v1/configuration/settings"))).GetProperty("areas").EnumerateArray()
            .SelectMany(x => x.GetProperty("settings").EnumerateArray()).Single(s => s.GetProperty("key").GetString() == ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal(key, setting.GetProperty("storedValue").GetString());
        Assert.Equal("Reserve officer", setting.GetProperty("allowedValues").EnumerateArray()
            .Single(c => c.GetProperty("code").GetString() == key).GetProperty("label").GetString());

        var document = await ReadAsync(await a.GetAsync("/api/v1/configuration/export"));
        var role = document.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("role").GetString() == key);
        Assert.Equal(("Reserve officer", RoleNames.Officer), (role.GetProperty("name").GetString(), role.GetProperty("basedOn").GetString()));
        Assert.False(role.TryGetProperty("retired", out _));

        var preview = await ReadAsync(await b.PostAsync("/api/v1/configuration/import/preview", new { document }));
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        var added = rows.Single(r => r.GetProperty("section").GetString() == "roles");
        var here = added.GetProperty("key").GetString();
        Assert.Equal(("Add", "Reserve officer"), (added.GetProperty("kind").GetString(), added.GetProperty("title").GetString()));
        var named = rows.Single(r => r.GetProperty("key").GetString() == ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal((here, "Reserve officer"), (named.GetProperty("incomingValue").GetString(), named.GetProperty("incomingNames").GetString()));

        await ReadAsync(await b.PostAsync("/api/v1/configuration/import", new { document, baseFingerprint = preview.GetProperty("baseFingerprint").GetString() }));
        var listed = (await ReadAsync(await b.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == here);
        Assert.Equal(("Custom", "Reserve officer"), (listed.GetProperty("kind").GetString(), listed.GetProperty("displayName").GetString()));
    }

    [Fact]
    public async Task ARefusedRow_StopsTheImport_WithItsReasonUnderItsKey()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var document = JsonNode.Parse((await ReadAsync(await admin.GetAsync("/api/v1/configuration/export"))).GetRawText())!;
        document["settings"]!.AsArray().Add(new JsonObject { ["key"] = ConfigurationKeys.AdultCriminalAge, ["value"] = "16" });
        document["settings"]!.AsArray().Add(new JsonObject { ["key"] = ConfigurationKeys.CaseStalledAfterDays, ["value"] = "12" });

        var preview = await ReadAsync(await admin.PostAsync("/api/v1/configuration/import/preview", new { document }));
        Assert.False(preview.GetProperty("canImport").GetBoolean());

        var refused = await Problem.ReadAsync(await admin.PostAsync("/api/v1/configuration/import", new
        {
            document,
            baseFingerprint = preview.GetProperty("baseFingerprint").GetString(),
        }), HttpStatusCode.BadRequest);
        Assert.Contains("17", refused.GetProperty("errors").GetProperty(ConfigurationKeys.AdultCriminalAge)[0].GetString());
        Assert.Equal("30", Effective(await ReadAsync(await admin.GetAsync("/api/v1/configuration/settings")), ConfigurationKeys.CaseStalledAfterDays));
    }

    [Fact]
    public async Task AFileThisBuildDoesNotRead_IsA400()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var wrong = await Problem.ReadAsync(await admin.PostAsync("/api/v1/configuration/import/preview", new
        {
            document = new { format = "something-else", version = 1, sections = new[] { "settings" }, settings = Array.Empty<object>() },
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(wrong));

        var missing = await Problem.ReadAsync(await admin.PostAsync("/api/v1/configuration/import/preview", new { }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
    }

    [Fact]
    public void ThePreviewAndImport_RefuseABodyOverOneMegabyte()
    {
        // Kestrel applies the endpoint's limit (a 413); the test server has no body-size feature to apply it to, so the
        // limit itself is checked. The document's own checks bound what a smaller body can hold.
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is "/api/v1/configuration/import" or "/api/v1/configuration/import/preview")
            .ToList();
        Assert.Equal(2, endpoints.Count);
        Assert.All(endpoints, e => Assert.Equal(1024 * 1024, e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize));
    }

    [Fact]
    public async Task AnOfficer_CannotExportPreviewOrImport()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        await Problem.ReadAsync(await officer.GetAsync("/api/v1/configuration/export"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/configuration/import/preview", new
        {
            document = new { format = "authority-records.agency-configuration", version = 1, sections = new[] { "settings" }, settings = Array.Empty<object>() },
        }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/configuration/import", new
        {
            document = new { format = "authority-records.agency-configuration", version = 1, sections = new[] { "settings" }, settings = Array.Empty<object>() },
            baseFingerprint = "x",
        }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AnImport_NeedsTheAntiforgeryToken()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var response = await admin.SendAsync(HttpMethod.Post, "/api/v1/configuration/import", new { sections = new[] { "settings" } }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }
}
