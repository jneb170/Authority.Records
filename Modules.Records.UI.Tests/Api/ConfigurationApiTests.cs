using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency settings through the HTTP API (roadmap 1.26), over the real host: the catalog view, changing and
/// resetting a setting, and the refusals the Configurations page gets from the same requests.
/// </summary>
public sealed class ConfigurationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static JsonElement Setting(JsonElement view, string key) =>
        view.GetProperty("areas").EnumerateArray()
            .SelectMany(a => a.GetProperty("settings").EnumerateArray())
            .Single(s => s.GetProperty("key").GetString() == key);

    private static async Task<JsonElement> ReadSettingsAsync(ApiClient client)
    {
        var response = await client.GetAsync("/api/v1/configuration/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
    }

    [Fact]
    public async Task Admin_SeesEverySettingByArea_ChangesOne_AndResetsIt()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var client = await host.SignedInAsync(admin);

        var view = await ReadSettingsAsync(client);
        var areas = view.GetProperty("areas").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToList();
        Assert.Contains("Time", areas);
        Assert.Contains("Cases", areas);
        Assert.DoesNotContain("System", areas);

        var stalled = Setting(view, ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal("WholeNumber", stalled.GetProperty("kind").GetString());
        Assert.Equal(1, stalled.GetProperty("minimum").GetInt32());
        Assert.Equal(365, stalled.GetProperty("maximum").GetInt32());
        Assert.True(stalled.GetProperty("canChange").GetBoolean());

        var set = await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}", new { value = "014" });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        stalled = Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal("Changed", stalled.GetProperty("status").GetString());
        Assert.Equal("14", stalled.GetProperty("storedValue").GetString());
        Assert.Equal("14", stalled.GetProperty("effectiveValue").GetString());

        var reset = await client.DeleteAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}");
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        stalled = Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal("Default", stalled.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, stalled.GetProperty("storedValue").ValueKind);

        // Set again after the reset: the soft-deleted row is restored rather than refused by the unique index.
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}", new { value = "21" })).StatusCode);
        Assert.Equal("21", Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseStalledAfterDays).GetProperty("storedValue").GetString());
    }

    [Fact]
    public async Task EachSetting_SaysWhereItsValueCameFrom_AndWhoChangedIt()
    {
        // Roadmap 3.11 PR 1 (D29): the source of the value in use (Default, State, Agency), and the name of the account that
        // last changed a stored value.
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var client = await host.SignedInAsync(admin);

        var view = await ReadSettingsAsync(client);
        Assert.Equal("TX", view.GetProperty("state").GetString());
        Assert.Equal("State", Setting(view, ConfigurationKeys.AdultCriminalAge).GetProperty("source").GetString());
        Assert.Equal("Default", Setting(view, ConfigurationKeys.CaseSupplementIntervalDays).GetProperty("source").GetString());
        // The state's floor is named as such, so a client can say "Texas minimum" rather than "Texas default", even where
        // the product's own default is the same number (the citation's 10 days to appear).
        Assert.True(Setting(view, ConfigurationKeys.AdultCriminalAge).GetProperty("atStateMinimum").GetBoolean());
        var citation = Setting(view, ConfigurationKeys.CitationMinimumDaysToAppearance);
        Assert.Equal(("State", true), (citation.GetProperty("source").GetString(), citation.GetProperty("atStateMinimum").GetBoolean()));
        Assert.False(Setting(view, ConfigurationKeys.CaseSupplementIntervalDays).GetProperty("atStateMinimum").GetBoolean());

        Assert.Equal(JsonValueKind.Null, Setting(view, ConfigurationKeys.CaseSupplementIntervalDays).GetProperty("changedBy").ValueKind);

        // The first administrator stores a value, then loses their name; a second one changes it: the name is the one who
        // changed it last, not the one who first stored it.
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseSupplementIntervalDays}", new { value = "45" })).StatusCode);
        var supplement = Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseSupplementIntervalDays);
        Assert.Equal("Agency", supplement.GetProperty("source").GetString());
        Assert.Equal(admin.DisplayName, supplement.GetProperty("changedBy").GetString());

        // Every role reads the settings, but who changed one is for those who change them or read the audit log.
        var officer = await host.CreateUserAsync(RoleNames.Officer, agencyId: ApiTestHost.AgencyB);
        using (var officerClient = await host.SignedInAsync(officer))
        {
            var seen = Setting(await ReadSettingsAsync(officerClient), ConfigurationKeys.CaseSupplementIntervalDays);
            Assert.Equal("Agency", seen.GetProperty("source").GetString());
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("changedBy").ValueKind);
        }
        var auditor = await host.CreateUserAsync(RoleNames.Auditor, agencyId: ApiTestHost.AgencyB);
        using (var auditorClient = await host.SignedInAsync(auditor))
        {
            Assert.Equal(admin.DisplayName,
                Setting(await ReadSettingsAsync(auditorClient), ConfigurationKeys.CaseSupplementIntervalDays).GetProperty("changedBy").GetString());
        }

        // An account with no name of its own is not named: the page never shows an e-mail address in place of a name.
        await host.ClearUserNamesAsync(admin.UserId);
        supplement = Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseSupplementIntervalDays);
        Assert.Equal(JsonValueKind.Null, supplement.GetProperty("changedBy").ValueKind);
        // Nor is one whose name is an e-mail address, as an old account can have.
        await host.NameUserAsync(admin.UserId, admin.Email, string.Empty);
        supplement = Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseSupplementIntervalDays);
        Assert.Equal(JsonValueKind.Null, supplement.GetProperty("changedBy").ValueKind);

        var second = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var secondClient = await host.SignedInAsync(second);
        Assert.Equal(HttpStatusCode.NoContent,
            (await secondClient.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseSupplementIntervalDays}", new { value = "50" })).StatusCode);
        Assert.Equal(second.DisplayName,
            Setting(await ReadSettingsAsync(client), ConfigurationKeys.CaseSupplementIntervalDays).GetProperty("changedBy").GetString());
    }

    [Fact]
    public async Task UnitScopeBackToTheWholeAgency_Is422_UntilConfirmed_WhetherSetOrReset()
    {
        // Roadmap 1.3R, R10 (PR 4a): by default a supervisor holds juvenile records for their division only.
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var client = await host.SignedInAsync(admin);
        const string route = $"/api/v1/configuration/settings/{ConfigurationKeys.OrganizationScope}";

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(route, new { value = "Units" })).StatusCode);
        var asked = await Problem.ReadAsync(await client.PutAsync(route, new { value = "AgencyWide" }), (HttpStatusCode)422);
        Assert.Equal("confirmation-required", Problem.Code(asked));
        Assert.NotEmpty(asked.GetProperty("opens").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(route, new { value = "AgencyWide", confirmRestrictedAccess = true })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(route, new { value = "Units" })).StatusCode);
        Assert.Equal("confirmation-required", Problem.Code(await Problem.ReadAsync(await client.DeleteAsync(route), (HttpStatusCode)422)));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{route}?confirmRestrictedAccess=true")).StatusCode);
        Assert.Equal("AgencyWide", Setting(await ReadSettingsAsync(client), ConfigurationKeys.OrganizationScope).GetProperty("effectiveValue").GetString());
    }

    [Fact]
    public async Task Refusals_Are400s_WithTheValidatorsFields()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var outOfRange = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}", new { value = "0" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(outOfRange));
        Assert.Contains("between 1 and 365", outOfRange.GetProperty("errors").GetProperty("Value")[0].GetString());

        // The legal floor: a Texas agency cannot set the adult age under 17.
        var underFloor = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.AdultCriminalAge}", new { value = "16" }), HttpStatusCode.BadRequest);
        Assert.Contains("at least 17", underFloor.GetProperty("errors").GetProperty("Value")[0].GetString());

        var unknown = await Problem.ReadAsync(
            await client.PutAsync("/api/v1/configuration/settings/FavouriteColour", new { value = "Blue" }), HttpStatusCode.BadRequest);
        Assert.True(unknown.GetProperty("errors").TryGetProperty("Key", out _), unknown.GetRawText());

        var missing = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseStalledAfterDays}", new { }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));

        var required = await Problem.ReadAsync(
            await client.DeleteAsync($"/api/v1/configuration/settings/{ConfigurationKeys.TimeZoneId}"), HttpStatusCode.BadRequest);
        Assert.Contains("required setting", required.GetProperty("errors").GetProperty("Key")[0].GetString());
    }

    [Fact]
    public async Task AnOfficer_ReadsTheSettings_ButCannotChangeOrResetThem()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var view = await ReadSettingsAsync(client);
        Assert.False(Setting(view, ConfigurationKeys.CaseIntakeMode).GetProperty("canChange").GetBoolean());

        var set = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseIntakeMode}", new { value = CaseIntakeModes.Manual }), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(set));
        await Problem.ReadAsync(await client.DeleteAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseIntakeMode}"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AChange_NeedsTheAntiforgeryToken()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var response = await client.SendAsync(HttpMethod.Put, $"/api/v1/configuration/settings/{ConfigurationKeys.CaseIntakeMode}",
            new { value = CaseIntakeModes.Manual }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task OneAgencysChange_IsNotSeenByAnother()
    {
        var adminA = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyA);
        var adminB = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var clientA = await host.SignedInAsync(adminA);
        using var clientB = await host.SignedInAsync(adminB);

        Assert.Equal(HttpStatusCode.NoContent,
            (await clientA.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.CaseSolvabilityThreshold}", new { value = "7" })).StatusCode);

        Assert.Equal("7", Setting(await ReadSettingsAsync(clientA), ConfigurationKeys.CaseSolvabilityThreshold).GetProperty("effectiveValue").GetString());
        var inB = Setting(await ReadSettingsAsync(clientB), ConfigurationKeys.CaseSolvabilityThreshold);
        Assert.Equal("Default", inB.GetProperty("status").GetString());
        Assert.Equal("0", inB.GetProperty("effectiveValue").GetString());
    }

    [Fact]
    public async Task AnEmptyList_IsStoredAsNone_AndABlankAllowedText_IsKept()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var client = await host.SignedInAsync(admin);

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.IncidentRequiredFields}", new { value = "none" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.PrintMarking}", new { value = "" })).StatusCode);

        var view = await ReadSettingsAsync(client);
        Assert.Equal("None", Setting(view, ConfigurationKeys.IncidentRequiredFields).GetProperty("storedValue").GetString());
        var marking = Setting(view, ConfigurationKeys.PrintMarking);
        Assert.Equal("", marking.GetProperty("storedValue").GetString());
        Assert.Equal(ConfigurationKeys.MaxPrintMarkingLength, marking.GetProperty("maxLength").GetInt32());
    }

    [Fact]
    public async Task TakeoverRoles_OfferOnlyRolesThatEditRecords()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var codes = Setting(await ReadSettingsAsync(client), ConfigurationKeys.LockTakeoverRoles)
            .GetProperty("allowedValues").EnumerateArray().Select(c => c.GetProperty("code").GetString()).ToList();
        Assert.Contains(RoleNames.Supervisor, codes);
        Assert.DoesNotContain(RoleNames.Analyst, codes);
        Assert.DoesNotContain(RoleNames.Dispatcher, codes);
    }

    [Fact]
    public async Task WithoutConfigRead_TheSettingsAre403_AndSignedOut401()
    {
        // Every default role reads the settings, so an agency's Dispatcher role is edited to lose config.read
        // (a fresh agency, whose role permissions nothing has cached yet).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            RolePermissions.For(RoleNames.Dispatcher).Where(p => p != Permissions.ConfigRead).ToList());
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, agencyId: agency);
        using var client = await host.SignedInAsync(dispatcher);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/configuration/settings"), HttpStatusCode.Forbidden)));

        using var anonymous = host.NewClient();
        Assert.Equal("unauthenticated",
            Problem.Code(await Problem.ReadAsync(await anonymous.GetAsync("/api/v1/configuration/settings"), HttpStatusCode.Unauthorized)));
    }
}
