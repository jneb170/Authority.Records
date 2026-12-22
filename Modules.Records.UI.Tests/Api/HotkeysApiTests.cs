using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// A user's own keyboard shortcuts by the older route (<c>/api/v1/me/hotkeys</c>, roadmap 5.3), which answers for one more
/// release for a page that was open when <c>/me/settings</c> took over (3.11, D29), over the real host: a user sets and resets their
/// own, a conflict or a browser-reserved key is refused on its field, another user's shortcuts are never read or changed, and
/// what the user set is what <c>/agency/settings</c> reports, which the React app and the classic pages both read.
/// </summary>
public sealed class HotkeysApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/hotkeys";
    private const string Settings = "/api/v1/agency/settings";

    private static object Body(string? @new = null, string? modify = null, string? save = null, string? release = null) =>
        new { @new, modify, save, release };

    private static string? Text(JsonElement e, string a, string b) =>
        e.GetProperty(a).GetProperty(b) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    [Fact]
    public async Task A_user_with_no_override_gets_the_agencys_shortcuts()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var mine = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal("Alt+N", Text(mine, "agency", "new"));
        Assert.Equal("Alt+N", Text(mine, "effective", "new"));
        Assert.Null(Text(mine, "overrides", "new"));
        Assert.Null(Text(mine, "overrides", "save"));
    }

    [Fact]
    public async Task A_user_overrides_a_shortcut_and_resets_it()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var set = await JsonAsync(await officer.PutAsync(Route, Body(save: "ctrl+shift+s", @new: "Alt+M")));
        Assert.Equal("Ctrl+Shift+S", Text(set, "overrides", "save"));
        Assert.Equal("Ctrl+Shift+S", Text(set, "effective", "save"));
        Assert.Equal("Alt+S", Text(set, "agency", "save"));
        Assert.Equal("F2", Text(set, "effective", "modify")); // not overridden: the agency's

        // The same answer the React app and the classic pages read.
        var settings = await JsonAsync(await officer.GetAsync(Settings));
        Assert.Equal("Ctrl+Shift+S", Text(settings, "hotkeys", "save"));
        Assert.Equal("Alt+M", Text(settings, "hotkeys", "new"));
        Assert.Equal("Ctrl+Shift+S", Text(await JsonAsync(await officer.GetAsync(Route)), "overrides", "save"));

        // Saving is of all four at once: leaving Save out goes back to the agency's.
        var reset = await JsonAsync(await officer.PutAsync(Route, Body(@new: "Alt+M")));
        Assert.Null(Text(reset, "overrides", "save"));
        Assert.Equal("Alt+S", Text(await JsonAsync(await officer.GetAsync(Settings)), "hotkeys", "save"));

        var cleared = await JsonAsync(await officer.PutAsync(Route, Body()));
        Assert.Null(Text(cleared, "overrides", "new"));
        Assert.Equal("Alt+N", Text(cleared, "effective", "new"));
    }

    /// <summary>It is one for every agency the user works in (roadmap 3.11, D25), and another may give Save other keys.</summary>
    [Fact]
    public async Task A_shortcut_equal_to_the_agencys_is_the_users_own_too()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var set = await JsonAsync(await officer.PutAsync(Route, Body(save: "alt+s")));

        Assert.Equal("Alt+S", Text(set, "overrides", "save"));
        Assert.Equal("Alt+S", Text(set, "effective", "save"));
    }

    [Fact]
    public async Task A_shortcut_another_action_uses_is_refused_on_its_field_and_nothing_is_saved()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        // Alt+N is the agency's New: Save cannot take it, and neither can two overrides take the same key.
        var taken = await Problem.ReadAsync(await officer.PutAsync(Route, Body(save: "Alt+N")), HttpStatusCode.BadRequest);
        Assert.Contains("already used for New", taken.GetProperty("errors").GetProperty("Save")[0].GetString());
        var twice = await Problem.ReadAsync(await officer.PutAsync(Route, Body(@new: "Alt+X", save: "alt+x")), HttpStatusCode.BadRequest);
        Assert.Contains("already used", twice.GetProperty("errors").GetProperty("Save")[0].GetString());

        Assert.Null(Text(await JsonAsync(await officer.GetAsync(Route)), "overrides", "save"));
    }

    [Theory]
    [InlineData("Ctrl+T", "reserved by the browser")]
    [InlineData("F5", "reserved by the browser")]
    [InlineData("Ctrl+K", "command palette")]
    [InlineData("S", "is not a shortcut")]
    public async Task A_key_the_browser_keeps_or_that_is_not_a_shortcut_is_refused(string key, string why)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var refused = await Problem.ReadAsync(await officer.PutAsync(Route, Body(modify: key)), HttpStatusCode.BadRequest);

        Assert.Contains(why, refused.GetProperty("errors").GetProperty("Modify")[0].GetString());
    }

    [Fact]
    public async Task Another_users_shortcuts_are_not_read_or_changed()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        await JsonAsync(await officer.PutAsync(Route, Body(save: "Ctrl+Shift+S")));

        // The route names no user, so a colleague's read and write are of their own.
        var theirs = await JsonAsync(await colleague.GetAsync(Route));
        Assert.Null(Text(theirs, "overrides", "save"));
        Assert.Equal("Alt+S", Text(await JsonAsync(await colleague.GetAsync(Settings)), "hotkeys", "save"));
        await JsonAsync(await colleague.PutAsync(Route, Body(modify: "Alt+Q")));
        await JsonAsync(await colleague.PutAsync(Route, Body()));

        var mine = await JsonAsync(await officer.GetAsync(Route));
        Assert.Equal("Ctrl+Shift+S", Text(mine, "overrides", "save"));
        // A user in the body or the query changes nothing: the request has no such field.
        var other = await host.CreateUserAsync(RoleNames.Officer);
        await JsonAsync(await colleague.PutAsync($"{Route}?userId={other.UserId}", new { userId = other.UserId, save = "Alt+Z" }));
        using var third = await host.SignedInAsync(other);
        Assert.Null(Text(await JsonAsync(await third.GetAsync(Route)), "overrides", "save"));
    }

    [Fact]
    public async Task Signed_out_is_refused_and_a_change_is_audited()
    {
        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync(Route), HttpStatusCode.Unauthorized);

        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        await JsonAsync(await officer.PutAsync(Route, Body(save: "Ctrl+Shift+S")));
        await JsonAsync(await officer.PutAsync(Route, Body(save: "Ctrl+Shift+S"))); // no change, no second row

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.EventType == "UserSettingsChanged").ToList();
        var row = Assert.Single(rows);
        Assert.Equal(account.UserId, row.UserId);
        Assert.Contains("Save", row.Message);
        var save = JsonDocument.Parse(row.Payload).RootElement.GetProperty("Changed").GetProperty("Shortcut: Save");
        Assert.Equal("Ctrl+Shift+S", save.GetProperty("To").GetString());
        Assert.Equal(JsonValueKind.Null, save.GetProperty("From").ValueKind);
    }
}
