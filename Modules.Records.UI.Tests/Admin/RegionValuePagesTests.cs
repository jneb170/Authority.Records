using System.Security.Claims;
using Bunit;
using MediatR;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Pages.Admin;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The Blazor pages over values an agency shares with its region (roadmap 3.11 PR 5, D15): the shortcuts page changes the
/// agency's own and shows whose each is; name linking and the Google Maps key are read by an agency's Admin and changed by a
/// region administrator alone.
/// </summary>
public sealed class RegionValuePagesTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly FakeSender _sender = new();
    private readonly MapsKey _maps = new();

    public RegionValuePagesTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<IHotkeyConfigService>(new NoBindings());
        _context.Services.AddSingleton<IGoogleMapsConfigService>(_maps);
    }

    public void Dispose() => _context.Dispose();

    private void SignInWith(params string[] permissions) =>
        _context.Services.AddSingleton<ICurrentUserContext>(new AuditUser { Permissions = permissions });

    // ---- Keyboard shortcuts ----

    [Fact]
    public void Each_shortcut_says_whose_it_is_and_a_locked_one_offers_no_change()
    {
        var page = _context.Render<HotkeySettings>();

        Assert.Equal(["This agency", "The region Locked", "The region", "Product default"], page.FindAll("tbody tr").Select(r => Squeeze(r.Children[2].TextContent)));
        var locked = page.FindAll("tbody tr").Single(r => r.TextContent.Contains("Locked", StringComparison.Ordinal));
        Assert.Empty(locked.QuerySelectorAll("button"));
        Assert.Contains("The region set this for every agency. Your agency's own, Alt+Q, is kept", locked.TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".alert"));
    }

    /// <summary>The region may give one action keys the agency chose for another: nobody at the agency did it, so the page says so.</summary>
    [Fact]
    public void Two_actions_left_with_the_same_keys_are_pointed_out()
    {
        _sender.Hotkeys[0] = _sender.Hotkeys[0] with { InUse = "Alt+G", Source = SettingSource.Agency };

        var page = _context.Render<HotkeySettings>();

        Assert.Contains("Save and New Record both use Alt+G, so only one of them works.", page.Find(".alert-warning").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_the_agencys_own_saves_no_choice_for_any_action()
    {
        var page = _context.Render<HotkeySettings>();
        Assert.True(Button(page, "Save Changes").HasAttribute("disabled"));

        Button(page, "Remove All of Our Own").Click();
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, null, null, null), Assert.Single(_sender.Sent));
    }

    /// <summary>
    /// What the page shows of the region's is not sent back as the agency's: the region may have changed it since, and the
    /// agency would be left with the old keys as its own choice, or refused over a shortcut nobody touched.
    /// </summary>
    [Fact]
    public void Saving_sends_the_agencys_own_choices_and_none_for_what_it_inherits()
    {
        _sender.Hotkeys[3] = new AgencyHotkeyDto(HotkeyActions.Release, "Alt+X", "Escape", SettingSource.Agency, Locked: false);
        var page = _context.Render<HotkeySettings>();

        page.FindAll("button").Single(b => b.GetAttribute("aria-label")?.StartsWith("Go back to Escape", StringComparison.Ordinal) == true).Click();
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, "Alt+M", null, null), Assert.Single(_sender.Sent));
    }

    /// <summary>The agency's own keys are its own also where the region gives the same, and can be taken away so it follows the region.</summary>
    [Fact]
    public void An_agencys_own_keys_that_equal_the_regions_can_be_removed()
    {
        _sender.Hotkeys[0] = _sender.Hotkeys[0] with { Source = SettingSource.Agency };
        var page = _context.Render<HotkeySettings>();

        page.FindAll("button").Single(b => b.GetAttribute("aria-label")?.StartsWith("Go back to Alt+B", StringComparison.Ordinal) == true).Click();
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, "Alt+M", null, null), Assert.Single(_sender.Sent));
    }

    /// <summary>A colleague changed another action while the page was open: a save here leaves theirs as they made it.</summary>
    [Fact]
    public void Saving_leaves_a_shortcut_changed_elsewhere_meanwhile_as_it_is_now()
    {
        _sender.Hotkeys[3] = _sender.Hotkeys[3] with { InUse = "Alt+X", Source = SettingSource.Agency };
        var page = _context.Render<HotkeySettings>();
        _sender.Hotkeys[0] = _sender.Hotkeys[0] with { InUse = "Alt+T", Source = SettingSource.Agency };
        _sender.Hotkeys[1] = _sender.Hotkeys[1] with { InUse = "Alt+E", Source = SettingSource.Region };

        page.FindAll("button").Single(b => b.GetAttribute("aria-label")?.StartsWith("Go back to Escape", StringComparison.Ordinal) == true).Click();
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand("Alt+T", null, null, null), Assert.Single(_sender.Sent));
    }

    /// <summary>Recording the keys an action would have anyway is no choice; recording others is.</summary>
    [Theory]
    [InlineData("Alt+K", "Alt+K")]
    [InlineData("alt+b", null)]
    public void A_recorded_shortcut_is_saved_as_the_agencys_own(string pressed, string? sent)
    {
        _sender.Hotkeys[0] = _sender.Hotkeys[0] with { InUse = "Alt+T", Source = SettingSource.Agency };
        _context.JSInterop.SetupModule("/js/keyCapture.js").Setup<string>("captureNextKey").SetResult(pressed);
        var page = _context.Render<HotkeySettings>();

        page.FindAll("button").Single(b => b.TextContent.Contains("Record a shortcut for New Record", StringComparison.Ordinal)).Click();
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(sent, "Alt+M", null, null), Assert.Single(_sender.Sent));
    }

    // ---- The agency's own lock (D20) ----

    private static AngleSharp.Dom.IElement SameForEveryone(IRenderedComponent<HotkeySettings> page, string action) =>
        page.FindAll("input[type=checkbox]").Single(c => c.GetAttribute("aria-label") == $"Everyone uses the agency's shortcut for {action}");

    /// <summary>Ticking it sends that lock alone: another action's is left as it is, and the region's stays the region's.</summary>
    [Fact]
    public void An_administrator_locks_one_shortcut_for_the_agencys_people()
    {
        var page = _context.Render<HotkeySettings>();
        Assert.True(SameForEveryone(page, "Save") is { } regions && regions.HasAttribute("checked") && regions.HasAttribute("disabled"));

        SameForEveryone(page, "Modify / Edit").Change(true);
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, "Alt+M", null, null, new AgencyHotkeyLocks(Modify: true)), Assert.Single(_sender.Sent));
    }

    /// <summary>Recording the keys the agency inherits is no choice of its own, but for a locked action it is: the lock is on them.</summary>
    [Fact]
    public void Recording_the_inherited_keys_of_a_locked_action_keeps_them_and_the_lock()
    {
        _sender.Hotkeys[1] = _sender.Hotkeys[1] with { LockedForPeople = true };
        _context.JSInterop.SetupModule("/js/keyCapture.js").Setup<string>("captureNextKey").SetResult("Alt+E");
        var page = _context.Render<HotkeySettings>();

        page.FindAll("button").Single(b => b.TextContent.Contains("Record a shortcut for Modify / Edit", StringComparison.Ordinal)).Click();
        Assert.True(SameForEveryone(page, "Modify / Edit").HasAttribute("checked"));
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, "Alt+E", null, null), Assert.Single(_sender.Sent));
    }

    [Fact]
    public void A_lock_is_shown_and_lifted_and_a_save_of_something_else_does_not_mention_it()
    {
        _sender.Hotkeys[1] = _sender.Hotkeys[1] with { LockedForPeople = true };
        _sender.Hotkeys[3] = new AgencyHotkeyDto(HotkeyActions.Release, "Alt+X", "Escape", SettingSource.Agency, Locked: false);
        var page = _context.Render<HotkeySettings>();
        Assert.True(SameForEveryone(page, "Modify / Edit").HasAttribute("checked"));

        page.FindAll("button").Single(b => b.GetAttribute("aria-label")?.StartsWith("Go back to Escape", StringComparison.Ordinal) == true).Click();
        Button(page, "Save Changes").Click();
        Assert.Equal(new UpdateAgencyHotkeysCommand(null, "Alt+M", null, null), _sender.Sent[^1]);

        SameForEveryone(page, "Modify / Edit").Change(false);
        Button(page, "Save Changes").Click();
        Assert.Equal(new AgencyHotkeyLocks(Modify: false), Assert.IsType<UpdateAgencyHotkeysCommand>(_sender.Sent[^1]).Locks);
    }

    /// <summary>Going back to the inherited keys unticks the lock; ticked again, it has to be sent, or the save would drop it in silence.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_ticked_again_after_the_agencys_keys_were_removed_is_saved(bool one)
    {
        _sender.Hotkeys[1] = _sender.Hotkeys[1] with { LockedForPeople = true };
        var page = _context.Render<HotkeySettings>();

        if (one)
            page.FindAll("button").Single(b => b.GetAttribute("aria-label")?.StartsWith("Go back to Alt+E", StringComparison.Ordinal) == true).Click();
        else
            Button(page, "Remove All of Our Own").Click();
        Assert.False(SameForEveryone(page, "Modify / Edit").HasAttribute("checked"));
        SameForEveryone(page, "Modify / Edit").Change(true);
        Button(page, "Save Changes").Click();

        Assert.Equal(new UpdateAgencyHotkeysCommand(null, null, null, null, new AgencyHotkeyLocks(Modify: true)), Assert.Single(_sender.Sent));
    }

    [Fact]
    public void Somebody_working_in_no_agency_is_offered_nothing_the_server_would_refuse()
    {
        _sender.Hotkeys.Clear();

        var page = _context.Render<HotkeySettings>();

        Assert.Contains("Choose an agency first.", page.Find("[role=status].alert-info").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("table, button"));
    }

    // ---- Name linking ----

    [Fact]
    public void An_agencys_admin_reads_the_regions_name_linking_and_cannot_change_it()
    {
        SignInWith(Permissions.AdminNameIndex, Permissions.AdminConfig);
        var page = _context.Render<NameIndexSettings>();

        Assert.Contains("Every new name entry creates a record.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("input"));
        Assert.Contains("only a region administrator can change this. If yours has none", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Contains("Save", StringComparison.Ordinal));
    }

    [Fact]
    public void A_region_administrator_changes_name_linking_as_a_setting_of_the_region()
    {
        SignInWith(Permissions.AdminNameIndex, Permissions.JurisdictionSettings);
        var page = _context.Render<NameIndexSettings>();
        page.Find("#autoLinkFbi").Change(true);
        page.FindAll("button").Single(b => b.TextContent.Contains("Save", StringComparison.Ordinal)).Click();

        Assert.Equal(new SetRegionSettingCommand(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On", false), Assert.Single(_sender.Sent));
    }

    // ---- The Google Maps key ----

    /// <summary>The key is a credential of the region: an agency's Admin sees that there is one, never the key.</summary>
    [Theory]
    [InlineData("AIza-region-key", "A key is configured")]
    [InlineData(null, "No key is configured")]
    public void An_agencys_admin_sees_whether_there_is_a_maps_key_and_never_the_key(string? key, string says)
    {
        _maps.Key = key;
        SignInWith(Permissions.AdminConfig);
        var page = _context.Render<LocationSettings>();

        Assert.Contains(says, page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("AIza-region-key", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("input"));
    }

    [Fact]
    public void A_region_administrator_changes_the_maps_key()
    {
        SignInWith(Permissions.AdminConfig, Permissions.JurisdictionSettings);
        Assert.NotNull(_context.Render<LocationSettings>().Find("#location-settings-api-key"));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<HotkeySettings> page, string text) =>
        page.FindAll("button").Single(b => b.TextContent.Contains(text, StringComparison.Ordinal));

    private static string Squeeze(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---- Setting an agency up ----

    /// <summary>The classic setup form says what the new agency has from its region, and what the region leaves it to choose (D17).</summary>
    [Fact]
    public void The_setup_form_lists_what_the_region_gives_a_new_agency()
    {
        SignInWith(Permissions.AgencySetUp);
        _context.Services.AddSingleton<IAgencyClock>(new ConfigurationsPrintSectionsTests.FakeClock());
        _context.Services.AddSingleton<AuthenticationStateProvider>(new SignedOut());
        _context.Services.AddSingleton<IAgencyManagementService>(new NoAgencies());
        var setup = new Setup();
        _context.Services.AddSingleton<IAgencySetupService>(setup);

        var page = _context.Render<Agencies>();
        page.Find("button:contains('Set up an agency')").Click();
        Assert.Equal(
            [
                "Session limit: 10 (a limit: the agency may be stricter, never looser)",
                "Close rule: Off (locked: the agency can't choose its own)",
                "Idle lock: 20 (the agency may choose its own)",
                "Name linking: On (one value for the whole region)",
            ],
            page.FindAll("li").Select(li => Squeeze(li.TextContent)));

        setup.FromRegion = [];
        page = _context.Render<Agencies>();
        page.Find("button:contains('Set up an agency')").Click();
        Assert.Empty(page.FindAll("li"));
        Assert.DoesNotContain("from the region", page.Markup, StringComparison.Ordinal);
    }

    private sealed class Setup : IAgencySetupService
    {
        public IReadOnlyList<AgencySetupRegionValue> FromRegion { get; set; } =
        [
            new("Limit", "Session limit", "10", RegionLock.Limit, RegionOnly: false),
            new("Fixed", "Close rule", "Off", RegionLock.Fixed, RegionOnly: false),
            new("Open", "Idle lock", "20", RegionLock.None, RegionOnly: false),
            new("Only", "Name linking", "On", RegionLock.None, RegionOnly: true),
        ];

        public Task<AgencySetupDefaults> GetDefaultsAsync() => Task.FromResult(new AgencySetupDefaults([], FromRegion, [], [], "", [], [], [], ""));
        public Task<AgencySetUpResult> SetUpAsync(SetUpAgencyCommand command) => throw new NotSupportedException();
    }

    private sealed class NoAgencies : IAgencyManagementService
    {
        public Task<List<Agency>> GetByJurisdictionAsync(Guid jurisdictionId) => Task.FromResult(new List<Agency>());
        public Task<Agency?> GetByIdAsync(Guid id) => throw new NotSupportedException();
        public Task<(bool Success, string? Error)> UpdateAsync(Guid id, string name, string code) => throw new NotSupportedException();
        public Task<(bool Success, string? Error)> DeleteAsync(Guid id) => throw new NotSupportedException();
    }

    private sealed class SignedOut : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal()));
    }

    private sealed class FakeSender : ISender
    {
        public List<object> Sent { get; } = [];

        public List<AgencyHotkeyDto> Hotkeys { get; } =
        [
            new(HotkeyActions.New, "Alt+B", "Alt+B", SettingSource.Region, Locked: false),
            new(HotkeyActions.Modify, "Alt+M", "Alt+E", SettingSource.Agency, Locked: false),
            new(HotkeyActions.Save, "Alt+G", "Alt+G", SettingSource.Region, Locked: true, OwnKept: "Alt+Q"),
            new(HotkeyActions.Release, "Escape", "Escape", SettingSource.Default, Locked: false),
        ];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)(object)(request switch
            {
                GetAgencyHotkeysQuery => Hotkeys,
                GetNameIndexSettingsQuery => new NameIndexSettingsDto(false),
                _ => throw new NotSupportedException(request.GetType().Name),
            }));

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        {
            Sent.Add(request);
            return Task.CompletedTask;
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class NoBindings : IHotkeyConfigService
    {
        public Task<HotkeyBindings> GetBindingsAsync() => throw new NotSupportedException();
        public void InvalidateCache() { }
    }

    private sealed class MapsKey : IGoogleMapsConfigService
    {
        public string? Key { get; set; }
        public Task<string?> GetApiKeyAsync() => Task.FromResult(Key);
        public void InvalidateCache() { }
    }
}
