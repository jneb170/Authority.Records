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

    /// <summary>A value the setting no longer has, left by an older or a newer version, is none of the person's own.</summary>
    [Fact]
    public void An_own_value_the_setting_does_not_have_is_passed_over()
    {
        Assert.Equal(new SettingInUse("system", SettingSource.Default), WithOwn(ConfigurationKeys.Theme, "sepia").InUse(ConfigurationKeys.Theme));
    }

    /// <summary>A stray row of a setting no person may hold changes nothing.</summary>
    [Fact]
    public void An_own_row_of_a_setting_no_person_holds_is_never_read()
    {
        Assert.All(SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Experience), d => Assert.True(d.Layers.HasFlag(SettingLayers.User)));
        Assert.Throws<InvalidOperationException>(() =>
            WithOwn(ConfigurationKeys.SessionIdleLockMinutes, "600").InUse(ConfigurationKeys.SessionIdleLockMinutes));
    }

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
