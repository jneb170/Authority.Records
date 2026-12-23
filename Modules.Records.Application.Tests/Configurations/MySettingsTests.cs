using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The reader of experience settings (<see cref="MySettings"/>, roadmap 3.11, D3 and D20): it answers with the agency's
/// value, the region's or the product's, takes a stored shortcut as its region's officers have been using it, and refuses a rule.
/// </summary>
public sealed class MySettingsTests
{
    private static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        [ConfigurationKeys.HotkeyNew] = "Alt+N",
        [ConfigurationKeys.HotkeyModify] = "F2",
        [ConfigurationKeys.HotkeySave] = "Alt+S",
        [ConfigurationKeys.HotkeyRelease] = "Escape",
    };

    public static TheoryData<string> Shortcuts => new(Defaults.Keys);

    private static MySettings Read(string key, string? region, bool locked = false, string? agency = null) =>
        MySettings.Over(AgencySettings.From(
            agency is null ? [] : [new StoredSetting(key, agency, null)],
            region is null ? null : [new RegionSetting(key, region, locked)]));

    [Theory]
    [MemberData(nameof(Shortcuts))]
    public void A_shortcut_is_the_regions_or_the_products(string key)
    {
        Assert.Equal(new SettingInUse(Defaults[key], SettingSource.Default), Read(key, region: null).InUse(key));
        Assert.Equal(new SettingInUse("Ctrl+Shift+Y", SettingSource.Region), Read(key, "Ctrl+Shift+Y").InUse(key));
        Assert.Equal("Ctrl+Shift+Y", Read(key, "Ctrl+Shift+Y", locked: true).Effective(key));
    }

    /// <summary>
    /// The shortcuts were saved for years with no rule. One the rules would refuse today (a browser's own key, a word, odd
    /// spacing) is still what is on the region's laminated card, so it is answered to the character.
    /// </summary>
    [Theory]
    [InlineData("Ctrl+T")]
    [InlineData("F5")]
    [InlineData("alt + q")]
    [InlineData("Insert")]
    public void A_stored_shortcut_the_rules_would_refuse_today_is_still_the_regions(string stored)
    {
        Assert.Equal(new SettingInUse(stored, SettingSource.Region), Read(ConfigurationKeys.HotkeySave, stored).InUse(ConfigurationKeys.HotkeySave));
    }

    [Theory]
    [MemberData(nameof(Shortcuts))]
    public void An_agencys_own_shortcut_is_in_use_unless_the_region_locked_its_own(string key)
    {
        Assert.Equal(new SettingInUse("Alt+Z", SettingSource.Agency), Read(key, "Alt+Q", agency: "Alt+Z").InUse(key));
        Assert.Equal(new SettingInUse("Alt+Q", SettingSource.Region), Read(key, "Alt+Q", locked: true, agency: "Alt+Z").InUse(key));
        Assert.Equal(new SettingInUse("Alt+Z", SettingSource.Agency), Read(key, region: null, agency: "Alt+Z").InUse(key));
    }

    private static MySettings WithOwn(string key, string own, string? region = null, bool locked = false, string? agency = null) =>
        MySettings.Over(
            AgencySettings.From(
                agency is null ? [] : [new StoredSetting(key, agency, null)],
                region is null ? null : [new RegionSetting(key, region, locked)]),
            new Dictionary<string, string> { [key] = own });

    /// <summary>D26 on the server: a person's own theme, else the product's. Reading with no person has none of anybody's.</summary>
    [Fact]
    public void A_persons_own_value_is_in_use_and_the_products_without_one()
    {
        Assert.Equal(new SettingInUse("dark", SettingSource.User), WithOwn(ConfigurationKeys.Theme, "dark").InUse(ConfigurationKeys.Theme));
        Assert.Equal(new SettingInUse("auto", SettingSource.Default), WithOwn(ConfigurationKeys.Theme, "dark").InUse(ConfigurationKeys.Density));
        Assert.Equal(new SettingInUse("system", SettingSource.Default), Read(ConfigurationKeys.Theme, region: null).InUse(ConfigurationKeys.Theme));
    }

    /// <summary>D7 and D20: a person's own is nearest them, and a lock above stops it as it stops an agency's.</summary>
    [Fact]
    public void A_lock_above_stops_a_persons_own_value()
    {
        const string key = ConfigurationKeys.HotkeySave;

        Assert.Equal(new SettingInUse("Alt+P", SettingSource.User), WithOwn(key, "Alt+P", region: "Alt+Q", agency: "Alt+Z").InUse(key));
        var locked = WithOwn(key, "Alt+P", region: "Alt+Q", locked: true, agency: "Alt+Z");
        Assert.Equal(new SettingInUse("Alt+Q", SettingSource.Region), locked.InUse(key));
        Assert.Equal(SettingSource.Region, locked.LockedBy(SettingsCatalog.Get(key)));
        Assert.Null(WithOwn(key, "Alt+P", region: "Alt+Q").LockedBy(SettingsCatalog.Get(key)));
    }

    // ---- By role, and every lock (D20 to D22) ----

    private const string Screen = ConfigurationKeys.StartingScreen;

    private static MySettings Starting(
        (string Value, bool Locked)? agency = null, (string Value, bool Locked)? role = null, string? own = null, Func<string, bool>? holds = null) =>
        MySettings.Over(
            AgencySettings.From(agency is { } a ? [new StoredSetting(Screen, a.Value, null, Locked: a.Locked)] : []),
            own is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [Screen] = own },
            role is { } r ? [new RoleSetting(Screen, r.Value, r.Locked)] : null,
            holds);

    /// <summary>The nearest value to the person, unless one above it is locked: every mix of the agency's, the role's and the person's own.</summary>
    [Theory]
    [CombinatorialValues]
    public void The_nearest_value_is_in_use_and_a_lock_stops_every_value_below_it(bool? agencyLocked, bool? roleLocked, bool own)
    {
        const string agencys = StartingScreens.FirstList, roles = StartingScreens.Search, mine = StartingScreens.Home;
        var settings = Starting(
            agencyLocked is { } a ? (agencys, a) : null, roleLocked is { } r ? (roles, r) : null, own ? mine : null);

        var expected = agencyLocked == true ? (agencys, SettingSource.Agency)
            : roleLocked == true ? (roles, SettingSource.Role)
            : own ? (mine, SettingSource.User)
            : roleLocked is not null ? (roles, SettingSource.Role)
            : agencyLocked is not null ? (agencys, SettingSource.Agency)
            : (StartingScreens.Default, SettingSource.Default);
        SettingSource? lockedBy = agencyLocked == true ? SettingSource.Agency : roleLocked == true ? SettingSource.Role : null;

        Assert.Equal(expected, InUse(settings, Screen));
        Assert.Equal(lockedBy, settings.LockedBy(SettingsCatalog.Get(Screen)));
    }

    private sealed class CombinatorialValuesAttribute : Xunit.Sdk.DataAttribute
    {
        public override IEnumerable<object?[]> GetData(System.Reflection.MethodInfo testMethod) =>
            from agency in new bool?[] { null, false, true }
            from role in new bool?[] { null, false, true }
            from own in new[] { false, true }
            select new object?[] { agency, role, own };
    }

    /// <summary>D11: the region's lock comes before the agency's, whose own value and lock are out of use while it lasts.</summary>
    [Fact]
    public void The_regions_lock_comes_before_the_agencys()
    {
        MySettings Locks(bool region) => MySettings.Over(
            AgencySettings.From([new StoredSetting(Save, "Alt+Z", null, Locked: true)], [new RegionSetting(Save, "Alt+Q", region)]),
            new Dictionary<string, string> { [Save] = "Alt+P" });
        var setting = SettingsCatalog.Get(Save);

        Assert.Equal((("Alt+Q", SettingSource.Region), SettingSource.Region, false), (InUse(Locks(true), Save), Locks(true).LockedBy(setting), Locks(true).AgencyLocked(setting)));
        Assert.Equal((("Alt+Z", SettingSource.Agency), SettingSource.Agency, true), (InUse(Locks(false), Save), Locks(false).LockedBy(setting), Locks(false).AgencyLocked(setting)));
    }

    /// <summary>
    /// D20: a screen somebody can't open is passed over for them at every layer, and a lock goes with the value it is on, so nobody
    /// is held to a page they would be refused.
    /// </summary>
    [Fact]
    public void A_screen_the_person_cannot_open_is_passed_over_with_its_lock()
    {
        Func<string, bool> evidenceOnly = p => p == Permissions.EvidenceRead;
        const string search = StartingScreens.Search, list = StartingScreens.FirstList;

        Assert.Equal((list, SettingSource.Agency), InUse(Starting((list, false), (search, false), holds: evidenceOnly), Screen));
        Assert.Equal((list, SettingSource.Agency), InUse(Starting((list, false), (search, true), own: search, holds: evidenceOnly), Screen));
        Assert.Equal((list, SettingSource.User), InUse(Starting((search, true), (search, true), own: list, holds: evidenceOnly), Screen));
        Assert.Null(Starting((search, true), (search, true), holds: evidenceOnly).LockedBy(SettingsCatalog.Get(Screen)));
        // The product's own is what is left; the sign-in then goes to the first page they can open, as it does today.
        Assert.Equal((StartingScreens.Default, SettingSource.Default), InUse(Starting(role: (search, true), holds: evidenceOnly), Screen));
        // With no person to ask about, as on the screen that sets them, nothing is passed over.
        Assert.Equal((search, SettingSource.Role), InUse(Starting((list, false), (search, false)), Screen));
    }

    /// <summary>A lock on a setting nobody below may hold, or a role's row of one a role may not, is a row edited by hand: neither counts.</summary>
    [Fact]
    public void A_row_no_command_writes_changes_nothing()
    {
        var settings = MySettings.Over(
            AgencySettings.From([new StoredSetting(ConfigurationKeys.RoleOrder, "Officer,Admin", null, Locked: true)]),
            new Dictionary<string, string>(), [new RoleSetting(Save, "Alt+Q", Locked: true), new RoleSetting(ConfigurationKeys.Theme, "dark", Locked: true)]);

        Assert.Null(settings.LockedBy(SettingsCatalog.Get(ConfigurationKeys.RoleOrder)));
        Assert.Equal(("Alt+S", SettingSource.Default), InUse(settings, Save));
        Assert.Equal(("system", SettingSource.Default), InUse(settings, ConfigurationKeys.Theme));
    }

    // ---- A person's own shortcut where another action has its keys (D25) ----

    private const string New = ConfigurationKeys.HotkeyNew;
    private const string Modify = ConfigurationKeys.HotkeyModify;
    private const string Save = ConfigurationKeys.HotkeySave;
    private const string Release = ConfigurationKeys.HotkeyRelease;

    private static MySettings Person((string Key, string Value)[] own, (string Key, string Value)[]? agency = null, (string Key, string Value, bool Locked)[]? region = null) =>
        MySettings.Over(
            AgencySettings.From(
                (agency ?? []).Select(a => new StoredSetting(a.Key, a.Value, null)),
                (region ?? []).Select(r => new RegionSetting(r.Key, r.Value, r.Locked))),
            own.ToDictionary(o => o.Key, o => o.Value));

    private static (string?, SettingSource) InUse(MySettings mine, string key) => (mine.InUse(key).Value, mine.InUse(key).Source);

    private static string? TakenBy(MySettings mine, string key) => mine.KeysTakenBy(SettingsCatalog.Get(key))?.Key;

    /// <summary>
    /// The person chose Alt+P for Save where it was free. In an agency that opens a record with Alt+P, pressing it can do only one
    /// thing: the agency's stands and the person has its Save, and the reader says which action has the keys.
    /// </summary>
    [Fact]
    public void An_own_shortcut_with_the_keys_of_another_of_the_agencys_is_not_used_there()
    {
        var elsewhere = Person([(Save, "Alt+P")]);
        Assert.Equal(("Alt+P", SettingSource.User), InUse(elsewhere, Save));
        Assert.Null(TakenBy(elsewhere, Save));

        var here = Person([(Save, "Alt+P")], agency: [(Modify, "alt + p"), (Save, "Alt+G")]);
        Assert.Equal(("Alt+G", SettingSource.Agency), InUse(here, Save));
        Assert.Equal(Modify, TakenBy(here, Save));
        Assert.Equal("Alt+P", here.Own(SettingsCatalog.Get(Save)));
        Assert.Null(TakenBy(here, Modify));
    }

    /// <summary>Two of the person's own may trade the agency's keys between them: judged together, nobody else has either.</summary>
    [Fact]
    public void Two_own_shortcuts_may_swap_the_agencys_keys()
    {
        var mine = Person([(Save, "F2"), (Modify, "Alt+S")]);

        Assert.Equal((("F2", SettingSource.User), ("Alt+S", SettingSource.User)), (InUse(mine, Save), InUse(mine, Modify)));
    }

    /// <summary>
    /// Two of the person's own came to have the same keys (each saved on another device), which are the agency's for a third action.
    /// Both give way, and both to the one that has the keys, not one to the other.
    /// </summary>
    [Fact]
    public void The_action_named_is_the_one_that_has_the_keys_in_the_end()
    {
        var mine = Person([(New, "Alt+P"), (Modify, "Alt+P")], agency: [(Save, "Alt+P")]);

        Assert.Equal((Save, Save), (TakenBy(mine, New), TakenBy(mine, Modify)));
        Assert.Equal(("Alt+N", "F2", "Alt+P"), (InUse(mine, New).Item1, InUse(mine, Modify).Item1, InUse(mine, Save).Item1));
    }

    /// <summary>One that gives way goes back to the agency's keys, which another of the person's own may have: that one gives way too.</summary>
    [Fact]
    public void A_shortcut_that_gives_way_can_make_another_give_way()
    {
        // Save has Release's Escape and so goes back to Alt+S, which the person gave to New.
        var mine = Person([(New, "Alt+S"), (Save, "Escape")]);

        Assert.Equal((("Alt+N", SettingSource.Default), ("Alt+S", SettingSource.Default)), (InUse(mine, New), InUse(mine, Save)));
        Assert.Equal((Save, Release), (TakenBy(mine, New), TakenBy(mine, Save)));
    }

    /// <summary>A lock is why the person's own is not used, whatever else has its keys, and the keys it locked are taken for the others.</summary>
    [Fact]
    public void Keys_the_region_locked_for_one_action_are_taken_for_the_others()
    {
        var mine = Person([(Modify, "Alt+P"), (Save, "Alt+Q")], region: [(Save, "Alt+P", true)]);

        Assert.Equal((("Alt+P", SettingSource.Region), ("F2", SettingSource.Default)), (InUse(mine, Save), InUse(mine, Modify)));
        Assert.Equal((null, Save), (TakenBy(mine, Save), TakenBy(mine, Modify)));

        // The keys the lock keeps the person from pressing for Save are free for another of their actions.
        var free = Person([(Modify, "Alt+Q"), (Save, "Alt+Q")], region: [(Save, "Alt+P", true)]);
        Assert.Equal(("Alt+Q", SettingSource.User), InUse(free, Modify));
    }

    /// <summary>
    /// Whatever a person chose anywhere, no two of their actions answer to the same keys where the agency's four are apart, and
    /// each is either the person's or what they would have without it.
    /// </summary>
    [Fact]
    public void Whatever_a_person_chose_each_action_has_keys_of_its_own()
    {
        string[] keys = [New, Modify, Save, Release];
        string?[] choices = [null, "Alt+N", "F2", "Alt+S", "Escape", "Alt+P"];
        foreach (var n in choices)
            foreach (var m in choices)
                foreach (var s in choices)
                    foreach (var r in choices)
                    {
                        (string Key, string Value)[] own = [.. keys.Zip([n, m, s, r]).Where(p => p.Second is not null).Select(p => (p.First, p.Second!))];
                        var mine = Person(own);

                        Assert.True(keys.Select(k => mine.Effective(k)).Distinct().Count() == 4, $"{n}, {m}, {s}, {r}: {string.Join(", ", keys.Select(k => mine.Effective(k)))}");
                        Assert.All(own, o => Assert.Equal(mine.InUse(o.Key).Source == SettingSource.User, TakenBy(mine, o.Key) is null));
                    }
    }

    [Fact]
    public void Other_values_of_the_persons_own_are_tried_without_changing_theirs()
    {
        var mine = Person([(Save, "Alt+P"), (ConfigurationKeys.Theme, "dark")]);

        var tried = mine.WithOwn(new Dictionary<string, string?> { [Save] = null, [New] = "Alt+Q" });

        Assert.Equal(("Alt+S", "Alt+Q", "dark"), (tried.Effective(Save), tried.Effective(New), tried.Effective(ConfigurationKeys.Theme)));
        Assert.Equal(("Alt+P", "Alt+N"), (mine.Effective(Save), mine.Effective(New)));
    }

    /// <summary>A value the setting no longer has, left by an older or a newer version, is none of the person's own.</summary>
    [Fact]
    public void An_own_value_the_setting_does_not_have_is_passed_over()
    {
        Assert.Equal(new SettingInUse("system", SettingSource.Default), WithOwn(ConfigurationKeys.Theme, "sepia").InUse(ConfigurationKeys.Theme));
    }

    /// <summary>
    /// So far no setting this reads is one a person may not hold, so nothing shows that a stray row of such a setting is passed
    /// over (<c>MySettings.Own</c>). The first one to be added fails here, and brings that test with it.
    /// </summary>
    [Fact]
    public void Every_experience_setting_is_one_a_person_may_hold_but_the_order_of_the_roles() =>
        Assert.Equal([ConfigurationKeys.RoleOrder],
            SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Experience && !d.Layers.HasFlag(SettingLayers.User)).Select(d => d.Key));

    [Fact]
    public void A_rule_setting_is_refused_so_no_rule_depends_on_who_asks()
    {
        var mine = MySettings.Over(AgencySettings.From([]));

        foreach (var d in SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Rule))
        {
            var refused = Assert.Throws<InvalidOperationException>(() => mine.Effective(d.Key));
            Assert.Contains("rule setting", refused.Message, StringComparison.Ordinal);
        }
        Assert.ThrowsAny<Exception>(() => mine.Effective("NoSuchSetting"));
    }
}
