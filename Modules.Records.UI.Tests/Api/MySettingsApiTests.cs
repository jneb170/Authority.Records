using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// What a person chose for themselves (<c>/api/v1/me/settings</c>, roadmap 3.11 PRs 8 and 9a, D25 to D29) over the real host: the theme
/// and density a new device starts with and their keyboard shortcuts, the same in every agency and in none, never another person's, changed one at a time,
/// audited, and kept from the demo account that visitors share.
/// </summary>
public sealed class MySettingsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/settings";

    private static object Body(params (string Key, string? Value)[] settings) =>
        new { settings = settings.Select(s => new { key = s.Key, value = s.Value }) };

    /// <summary>The setting's value in use and the layer it came from.</summary>
    private static (string? Value, string? Source) Setting(JsonElement mine, string key)
    {
        var setting = Assert.Single(mine.GetProperty("settings").EnumerateArray(), s => s.GetProperty("key").GetString() == key);
        Assert.Equal(JsonValueKind.Null, setting.GetProperty("lockedBy").ValueKind);
        return (setting.GetProperty("value").GetString(), setting.GetProperty("source").GetString());
    }

    private static async Task<JsonElement> ReadAsync(ApiClient client) => await JsonAsync(await client.GetAsync(Route));

    private static async Task<JsonElement> SaveAsync(ApiClient client, params (string Key, string? Value)[] settings) =>
        await JsonAsync(await client.PutAsync(Route, Body(settings)));

    [Fact]
    public async Task Somebody_who_chose_nothing_has_the_products_values()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var mine = await ReadAsync(officer);

        Assert.True(mine.GetProperty("canSave").GetBoolean());
        string[] known =
        [
            "Density", "HomeCaseQueues", "HomeNewButtons", "HomeNumbers", "HomeRecordsWork", "HomeReviewWork",
            "HotkeyModify", "HotkeyNew", "HotkeyRelease", "HotkeySave", "StartingScreen", "Theme",
        ];
        Assert.Equal(
            known.Concat(ListSettings.All.SelectMany(l => new[] { l.ColumnsKey, l.FilterKey }).OfType<string>()).Order(StringComparer.Ordinal),
            mine.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("key").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(("system", "Default"), Setting(mine, ConfigurationKeys.Theme));
        Assert.Equal(("auto", "Default"), Setting(mine, ConfigurationKeys.Density));
        Assert.Equal(("Alt+S", "Default"), Setting(mine, ConfigurationKeys.HotkeySave));
        // The home page goes by the person's roles until somebody chooses (Documents/specs/web-home.md).
        Assert.Equal((HomeWork.Automatic, "Default"), Setting(mine, ConfigurationKeys.HomeReviewWork));
    }

    /// <summary>What a person chose is what the screens are given to listen for, and nobody else's.</summary>
    [Fact]
    public async Task A_shortcut_is_what_the_screens_are_given_and_is_audited()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var set = await SaveAsync(officer, (ConfigurationKeys.HotkeySave, "ctrl+shift+s"));

        Assert.Equal(("Ctrl+Shift+S", "User"), Setting(set, ConfigurationKeys.HotkeySave));
        var save = Assert.Single(set.GetProperty("settings").EnumerateArray(), s => s.GetProperty("key").GetString() == ConfigurationKeys.HotkeySave);
        Assert.Equal(
            ("Ctrl+Shift+S", "Alt+S", "Default", JsonValueKind.Null),
            (save.GetProperty("ownValue").GetString(), save.GetProperty("inheritedValue").GetString(), save.GetProperty("inheritedSource").GetString(), save.GetProperty("keysTakenBy").ValueKind));
        Assert.Equal("Ctrl+Shift+S", await SaveKeysAsync(officer));
        Assert.Equal("Alt+S", await SaveKeysAsync(colleague));

        await SaveAsync(officer, (ConfigurationKeys.HotkeySave, null));
        Assert.Equal("Alt+S", await SaveKeysAsync(officer));

        var changes = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.EventType == "UserSettingsChanged").OrderBy(r => r.OccurredOnUtc)
            .Select(r => JsonDocument.Parse(r.Payload).RootElement.GetProperty("Changed").GetProperty("Shortcut: Save"))
            .Select(c => (c.GetProperty("From").GetString(), c.GetProperty("To").GetString()));
        Assert.Equal([(null, "Ctrl+Shift+S"), ("Ctrl+Shift+S", null)], changes);

        static async Task<string?> SaveKeysAsync(ApiClient client) =>
            (await JsonAsync(await client.GetAsync("/api/v1/agency/settings"))).GetProperty("hotkeys").GetProperty("save").GetString();
    }

    /// <summary>Two actions cannot have the same keys: refused on the shortcut that was sent, by its place in the list, and nothing is saved.</summary>
    [Fact]
    public async Task A_shortcut_whose_keys_another_action_has_is_refused_on_its_value()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var refused = await Problem.ReadAsync(
            await officer.PutAsync(Route, Body((ConfigurationKeys.Theme, "dark"), (ConfigurationKeys.HotkeySave, "Alt+N"))), HttpStatusCode.BadRequest);

        var error = Assert.Single(refused.GetProperty("errors").EnumerateObject());
        Assert.Equal(("Settings[1].Value", "Alt+N is already used for New. Choose another shortcut."), (error.Name, error.Value[0].GetString()));
        Assert.Equal(("system", "Default"), Setting(await ReadAsync(officer), ConfigurationKeys.Theme));
    }

    /// <summary>Each save changes what it names, so one device never takes back what another has just changed.</summary>
    [Fact]
    public async Task A_person_sets_one_setting_at_a_time_and_goes_back()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var desk = await host.SignedInAsync(account);
        using var car = await host.SignedInAsync(account);

        Assert.Equal(("dark", "User"), Setting(await SaveAsync(desk, (ConfigurationKeys.Theme, "dark")), ConfigurationKeys.Theme));
        var both = await SaveAsync(car, (ConfigurationKeys.Density, " comfortable "));
        Assert.Equal(("dark", "User"), Setting(both, ConfigurationKeys.Theme));
        Assert.Equal(("comfortable", "User"), Setting(both, ConfigurationKeys.Density));
        Assert.Equal(("comfortable", "User"), Setting(await ReadAsync(desk), ConfigurationKeys.Density));

        // No value takes it away, and so does the value they would have without one.
        Assert.Equal(("system", "Default"), Setting(await SaveAsync(desk, (ConfigurationKeys.Theme, null)), ConfigurationKeys.Theme));
        var reset = await SaveAsync(car, (ConfigurationKeys.Density, "auto"));
        Assert.Equal(("auto", "Default"), Setting(reset, ConfigurationKeys.Density));
    }

    [Theory]
    [InlineData("Theme", "sepia", "settings[0].value")]
    [InlineData("Theme", "<script>", "settings[0].value")]
    [InlineData("HotkeySave", "Ctrl+T", "settings[0].value")] // the browser's own keys
    [InlineData("HotkeySave", "Garcia, Maria", "settings[0].value")]
    [InlineData("SessionIdleLockMinutes", "600", "settings[0].key")] // a rule: never a person's
    [InlineData("TimeZoneId", "UTC", "settings[0].key")]
    [InlineData("NoSuchSetting", "on", "settings[0].key")]
    [InlineData("theme", "dark", "settings[0].key")]
    [InlineData(null, "dark", "settings[0].key")]
    public async Task A_setting_that_is_not_a_persons_own_or_a_value_it_does_not_have_is_refused(string? key, string value, string field)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var refused = await Problem.ReadAsync(await officer.PutAsync(Route, Body((key!, value), (ConfigurationKeys.Density, "compact"))), HttpStatusCode.BadRequest);

        Assert.Equal([field], refused.GetProperty("errors").EnumerateObject().Select(e => e.Name.ToLowerInvariant()));
        // Refused as a whole: the good half is not saved.
        Assert.Equal(("auto", "Default"), Setting(await ReadAsync(officer), ConfigurationKeys.Density));
    }

    [Fact]
    public async Task A_change_of_nothing_or_of_one_setting_twice_is_refused()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        foreach (var body in new[]
                 {
                     Body(), new { }, new { settings = (object?)null }, new { settings = new object?[] { null } },
                     Body((ConfigurationKeys.Theme, "dark"), (ConfigurationKeys.Theme, "light")),
                 })
        {
            var answer = await officer.PutAsync(Route, body);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        }
        Assert.Equal(("system", "Default"), Setting(await ReadAsync(officer), ConfigurationKeys.Theme));
    }

    /// <summary>The route names no user, so nobody reads or changes a colleague's, whatever they send.</summary>
    [Fact]
    public async Task Another_persons_settings_are_not_read_or_changed()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var colleague = await host.SignedInAsync(other);
        await SaveAsync(officer, (ConfigurationKeys.Theme, "dark"));

        Assert.Equal(("system", "Default"), Setting(await ReadAsync(colleague), ConfigurationKeys.Theme));
        await JsonAsync(await officer.PutAsync($"{Route}?userId={other.UserId}",
            new { userId = other.UserId, settings = new[] { new { key = ConfigurationKeys.Theme, value = "light", userId = other.UserId } } }));

        Assert.Equal(("system", "Default"), Setting(await ReadAsync(colleague), ConfigurationKeys.Theme));
        Assert.Equal(("light", "User"), Setting(await ReadAsync(officer), ConfigurationKeys.Theme));
    }

    /// <summary>D25: a person's own values are theirs, not one for each agency they work in.</summary>
    [Fact]
    public async Task They_are_the_same_in_every_agency_the_person_works_in()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        await host.AddMembershipAsync(account.UserId, ApiTestHost.AgencyB);
        using var officer = await host.SignedInAsync(account);
        officer.StateAgency(ApiTestHost.AgencyA);
        await SaveAsync(officer, (ConfigurationKeys.Theme, "dark"));

        var moved = await JsonAsync(await officer.PutAsync("/api/v1/auth/active-agency", new { agencyId = ApiTestHost.AgencyB }));
        Assert.Equal(ApiTestHost.AgencyB, moved.GetProperty("agencyId").GetGuid());
        officer.StateAgency(ApiTestHost.AgencyB);

        Assert.Equal(("dark", "User"), Setting(await ReadAsync(officer), ConfigurationKeys.Theme));
    }

    /// <summary>
    /// "Signed in" is all it asks (the spec's "Permissions, visibility and audit"): a Super user, and an administrator working in no
    /// agency, keep theirs, each apart. Their change is in the trail with no agency and no region, so no agency's log shows it.
    /// </summary>
    [Theory]
    [InlineData(RoleNames.Super)]
    [InlineData(RoleNames.Admin)]
    public async Task Somebody_who_works_in_no_agency_has_their_own(string role)
    {
        var account = await host.CreateUserAsync(role, Guid.Empty);
        using var client = await host.SignedInAsync(account);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await client.GetAsync("/api/v1/auth/me"))).GetProperty("agencyId").ValueKind);

        Assert.True((await ReadAsync(client)).GetProperty("canSave").GetBoolean());
        await SaveAsync(client, (ConfigurationKeys.Theme, "dark"));
        Assert.Equal(("dark", "User"), Setting(await ReadAsync(client), ConfigurationKeys.Theme));

        using var another = await host.SignedInAsync(await host.CreateUserAsync(role, Guid.Empty));
        Assert.Equal(("system", "Default"), Setting(await ReadAsync(another), ConfigurationKeys.Theme));

        var row = Assert.Single(await host.AuditRowsOfAsync(account.UserId), r => r.EventType == "UserSettingsChanged");
        Assert.Null(row.AgencyId);
        Assert.True(row.JurisdictionId is null || row.JurisdictionId == Guid.Empty, $"In region {row.JurisdictionId}.");
    }

    [Fact]
    public async Task Signed_out_is_refused_and_a_change_needs_the_antiforgery_token()
    {
        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync(Route), HttpStatusCode.Unauthorized);

        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        officer.AntiforgeryToken = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PutAsync(Route, Body((ConfigurationKeys.Theme, "dark")))).StatusCode);
        Assert.Equal(("system", "Default"), Setting(await ReadAsync(officer), ConfigurationKeys.Theme));
    }

    [Fact]
    public async Task A_change_is_audited_with_the_old_and_new_value_and_saving_the_same_is_not()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        await SaveAsync(officer, (ConfigurationKeys.Theme, "dark"), (ConfigurationKeys.Density, "auto"));
        await SaveAsync(officer, (ConfigurationKeys.Theme, "dark"));
        await SaveAsync(officer, (ConfigurationKeys.Theme, null));

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.EventType == "UserSettingsChanged")
            .OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((account.UserId, "UserPreference", ApiTestHost.AgencyA), (r.UserId, r.RecordType, r.AgencyId)));
        Assert.Equal("Own settings changed: Screen theme.", rows[0].Message);
        var changed = JsonDocument.Parse(rows[0].Payload).RootElement.GetProperty("Changed");
        Assert.Equal(["Screen theme"], changed.EnumerateObject().Select(p => p.Name));
        Assert.Equal((JsonValueKind.Null, "dark"), (changed.GetProperty("Screen theme").GetProperty("From").ValueKind, changed.GetProperty("Screen theme").GetProperty("To").GetString()));
        var back = JsonDocument.Parse(rows[1].Payload).RootElement.GetProperty("Changed").GetProperty("Screen theme");
        Assert.Equal(("dark", JsonValueKind.Null), (back.GetProperty("From").GetString(), back.GetProperty("To").ValueKind));
    }

    // ---- Lists (PR 9b) ----

    /// <summary>The columns are kept once each in the list's order, a list as the product has it keeps no row, and the filter is one of its own.</summary>
    [Fact]
    public async Task A_list_keeps_the_columns_left_out_and_the_filter_it_starts_with()
    {
        const string columns = ConfigurationKeys.IncidentListColumns, filter = ConfigurationKeys.IncidentListFilter;
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        Assert.Equal(("None", "Default"), Setting(await ReadAsync(officer), columns));
        Assert.Equal(("All", "Default"), Setting(await ReadAsync(officer), filter));

        var saved = await SaveAsync(officer, (columns, " created, lock,created"), (filter, "Open"));
        Assert.Equal(("lock,created", "User"), Setting(saved, columns));
        Assert.Equal(("Open", "User"), Setting(saved, filter));

        // Everything shown, and the list's own start, are no choice of theirs (D36).
        var back = await SaveAsync(officer, (columns, "None"), (filter, "All"));
        Assert.Equal(("None", "Default"), Setting(back, columns));
        Assert.Equal(("All", "Default"), Setting(back, filter));

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.EventType == "UserSettingsChanged").OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Own settings changed: Incident list columns left out, Incident list starting filter.", r.Message));
    }

    /// <summary>What names a row, its status and a caution can't be left out; a starting filter that would hide active warrants is none.</summary>
    [Theory]
    [InlineData(ConfigurationKeys.WarrantListColumns, "received,cautions")]
    [InlineData(ConfigurationKeys.WarrantListColumns, "status")]
    [InlineData(ConfigurationKeys.NameListColumns, "dob")]
    [InlineData(ConfigurationKeys.WarrantListFilter, "Served")]
    [InlineData(ConfigurationKeys.ProtectionOrderListFilter, "Expired")]
    [InlineData(ConfigurationKeys.IncidentListFilter, "Garcia")]
    public async Task A_column_or_filter_the_list_does_not_offer_is_refused(string key, string value)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        await Problem.ReadAsync(await officer.PutAsync(Route, Body((key, value))), HttpStatusCode.BadRequest);
        Assert.Equal("Default", Setting(await ReadAsync(officer), key).Item2);
    }

    // ---- The demo (D27) ----

    /// <summary>
    /// Visitors past the hourly number of accounts share one, so whatever it kept would change under all of them: it keeps no
    /// setting and no shortcut, and says so before anybody tries.
    /// </summary>
    [Fact]
    public async Task The_shared_demo_account_keeps_no_settings_and_no_shortcuts()
    {
        using var demo = await host.SignedInAsync(await SharedDemoAccountAsync());

        Assert.False((await ReadAsync(demo)).GetProperty("canSave").GetBoolean());

        foreach (var refused in new[]
                 {
                     await demo.PutAsync(Route, Body((ConfigurationKeys.Theme, "dark"))),
                     await demo.PutAsync(Route, Body((ConfigurationKeys.Theme, null))),
                     await demo.PutAsync(Route, Body((ConfigurationKeys.HotkeySave, "Ctrl+Shift+S"))),
                 })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity);
            Assert.Equal(SharedDemoAccount.OwnSettingsCode, Problem.Code(problem));
            Assert.Contains("shared by several visitors", problem.GetProperty("detail").GetString());
        }

        Assert.Equal(("system", "Default"), Setting(await ReadAsync(demo), ConfigurationKeys.Theme));
        Assert.Equal(("Alt+S", "Default"), Setting(await ReadAsync(demo), ConfigurationKeys.HotkeySave));
    }

    [Fact]
    public async Task A_visitors_own_demo_account_keeps_theirs()
    {
        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, demoVisitor: true));

        Assert.True((await ReadAsync(visitor)).GetProperty("canSave").GetBoolean());
        Assert.Equal(("dark", "User"), Setting(await SaveAsync(visitor, (ConfigurationKeys.Theme, "dark")), ConfigurationKeys.Theme));
        Assert.Equal(("Ctrl+Shift+S", "User"), Setting(await SaveAsync(visitor, (ConfigurationKeys.HotkeySave, "Ctrl+Shift+S")), ConfigurationKeys.HotkeySave));
    }

    /// <summary>The account matched by the demo's e-mail address (the host sets no other, so the default).</summary>
    private async Task<TestAccount> SharedDemoAccountAsync()
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByEmailAsync(DemoUserMatching.DefaultDemoEmail));
        var user = new ApplicationUser
        {
            UserName = DemoUserMatching.DefaultDemoEmail,
            Email = DemoUserMatching.DefaultDemoEmail,
            EmailConfirmed = true,
            FirstName = "Demo",
            LastName = "Account",
            IsActive = true,
            JurisdictionId = ApiTestHost.JurisdictionId,
            AgencyId = ApiTestHost.AgencyA,
        };
        Assert.True((await users.CreateAsync(user, ApiTestHost.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, RoleNames.Supervisor)).Succeeded);
        // This host's demo is off, so the account needs a second factor as any other does (roadmap 1.5, D16).
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return new TestAccount(Guid.Parse(user.Id), user.Email, "Demo Account", await users.GetAuthenticatorKeyAsync(user));
    }
}
