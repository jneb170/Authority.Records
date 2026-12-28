using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency's modules through the HTTP API (roadmap 1.3): an administrator lists them and switches one off, and its
/// routes then answer 403 for everyone in that agency, and only there.
/// </summary>
public sealed class ModuleApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Admin_ListsModules_WithTheAgencysChoiceAndTheirPermissions()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var response = await client.GetAsync("/api/v1/modules");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var modules = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

        var keys = modules.EnumerateArray().Select(m => m.GetProperty("key").GetString()).ToList();
        Assert.Equal(ModuleCatalog.All.Select(m => m.Key), keys);
        var cases = modules.EnumerateArray().Single(m => m.GetProperty("key").GetString() == ModuleCatalog.Cases);
        Assert.True(cases.GetProperty("switchable").GetBoolean());
        Assert.Equal(ModuleCatalog.Incidents, Assert.Single(cases.GetProperty("dependsOn").EnumerateArray()).GetString());
        Assert.Contains(cases.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.CaseSupervise);
    }

    [Fact]
    public async Task SwitchingIncidentsOff_RefusesTheIncidentRoutes_InThatAgencyOnly_UntilSwitchedBackOn()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, ApiTestHost.AgencyB);
        using var adminClient = await host.SignedInAsync(admin);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB);
        using var clientB = await host.SignedInAsync(officerB);
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        using var clientA = await host.SignedInAsync(officerA);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync("/api/v1/incidents")).StatusCode);
        var arrest = await ApiRecords.CreateArrestAsync(clientB);

        var off = await adminClient.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();

        try
        {
            // The agency's choice, said plainly: not the role message (roadmap 1.3).
            var refused = await Problem.ReadAsync(await clientB.GetAsync("/api/v1/incidents"), HttpStatusCode.Forbidden);
            Assert.Equal("module-switched-off", Problem.Code(refused));
            Assert.Equal(ModuleCatalog.Incidents, refused.GetProperty("module").GetString());
            Assert.Equal("Incidents", refused.GetProperty("moduleName").GetString());
            Assert.Equal(JsonValueKind.Null, refused.GetProperty("dependsOn").ValueKind);
            Assert.Equal("Incidents is switched off for this agency.", refused.GetProperty("detail").GetString());
            var create = await Problem.ReadAsync(await clientB.PostAsync("/api/v1/incidents", new { description = "x" }), HttpStatusCode.Forbidden);
            Assert.Equal("module-switched-off", Problem.Code(create));
            Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync("/api/v1/incidents")).StatusCode);
            // A handler that checks incident.read itself (an arrest's incidents) says the same as the request guard.
            var linked = await Problem.ReadAsync(
                await clientB.GetAsync($"/api/v1/arrests/{arrest}/incidents"), HttpStatusCode.Forbidden);
            Assert.Equal("module-switched-off", Problem.Code(linked));
            Assert.Equal(ModuleCatalog.Incidents, linked.GetProperty("module").GetString());

            // /auth/me says which modules are off, and why: cases is off because it needs incidents.
            var me = await (await clientB.GetAsync("/api/v1/auth/me")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
            var switchedOff = me.GetProperty("switchedOffModules").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!);
            Assert.Equal([ModuleCatalog.Cases, ModuleCatalog.Incidents], switchedOff.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(JsonValueKind.Null, switchedOff[ModuleCatalog.Incidents].GetProperty("dependsOn").ValueKind);
            Assert.Equal(ModuleCatalog.Incidents, switchedOff[ModuleCatalog.Cases].GetProperty("dependsOn").GetString());
            Assert.Equal("Incidents", switchedOff[ModuleCatalog.Cases].GetProperty("dependsOnName").GetString());
            var meA = await (await clientA.GetAsync("/api/v1/auth/me")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
            Assert.Empty(meA.GetProperty("switchedOffModules").EnumerateArray());

            var modules = await (await adminClient.GetAsync("/api/v1/modules")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
            var cases = modules.EnumerateArray().Single(m => m.GetProperty("key").GetString() == ModuleCatalog.Cases);
            Assert.True(cases.GetProperty("isSwitchedOn").GetBoolean());
            Assert.False(cases.GetProperty("isEnabled").GetBoolean());
        }
        finally
        {
            // Incidents back on gives the records roles their check of approved reports (incident.records-check, restricted
            // access; post-MVP item 14), so the switch is confirmed.
            var on = await adminClient.PutAsync(
                $"/api/v1/modules/{ModuleCatalog.Incidents}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true });
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task ACoreModule_CannotBeSwitchedOff()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var problem = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Administration}", new { enabled = false, expectedVersion = 0 }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("ModuleKey", out _));
    }

    [Fact]
    public async Task AStaleVersion_IsRefused()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var first = await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}", new { enabled = false, expectedVersion = 0 });
        var version = (await first.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        try
        {
            var stale = await Problem.ReadAsync(
                await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}", new { enabled = true, expectedVersion = 0 }),
                (HttpStatusCode)422);
            Assert.Equal("refused", Problem.Code(stale));
        }
        finally
        {
            await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}", new { enabled = true, expectedVersion = version });
        }
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Supervisor)]
    public async Task ARoleWithoutAdminRoles_IsRefused(string role)
    {
        var user = await host.CreateUserAsync(role);
        using var client = await host.SignedInAsync(user);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/modules"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}", new { enabled = false, expectedVersion = 0 }),
            HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheModuleRoutes()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var document = await (await client.GetAsync("/api/v1/openapi.json")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

        var paths = document.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/v1/modules").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/v1/modules/{key}").TryGetProperty("put", out _));
    }
}
