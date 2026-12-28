using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;
using Fakes = Modules.Records.UI.Tests.Admin.ConfigurationsPrintSectionsTests;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// Roadmap 3.11 PR 1 (D30): the Agency Settings page says where each value in use came from ("Set by"): this agency,
/// the agency's state (its default, or the law's minimum), or the product; a stored value's status beside it, and who
/// last changed it. An unset value carries no "Default" badge beside a state's name, which read as a contradiction.
/// </summary>
public sealed class ConfigurationsSetByTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly Fakes.SettingsService _settings = new();
    private readonly AuditUser _user = new();

    public ConfigurationsSetByTests()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(_settings);
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new Fakes.TexasAgency());
        _context.Services.AddSingleton<ISender>(new Fakes.NoLogoSender());
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
    }

    public void Dispose() => _context.Dispose();

    private static AgencySettingDto Setting(
        string key, string? stored, string? effective, SettingSource source, SettingStatus status,
        DateTime? changedAtUtc = null, string? changedBy = null, bool atStateMinimum = false,
        string? regionsValue = null, RegionLock regionLock = RegionLock.None, bool lockedOut = false)
    {
        var d = SettingsCatalog.Get(key);
        return new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(StateProfile.Texas), d.Maximum, null,
            d.AllowedValues, null, d.Required, CanChange: true, d.Default(StateProfile.Texas), d.UnsetMeans, stored, effective,
            status, null, changedAtUtc, source, atStateMinimum, changedBy,
            regionsValue ?? d.Default(StateProfile.Texas), regionsValue is null ? SettingSource.Default : SettingSource.Region, regionLock, lockedOut);
    }

    private string[] SetByCell(string state, AgencySettingDto setting)
    {
        _settings.View = new AgencySettingsView(state, [new AgencySettingAreaDto(SettingAreas.Cases, [setting])], []);
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();
        var row = page.FindAll("tbody tr").Single(r => r.TextContent.Contains(setting.Key, StringComparison.Ordinal));
        // The source and the status are separate elements on two lines: joined with a space here as a reader hears them.
        return [string.Join(' ', row.Children[2].QuerySelectorAll("span").Select(e => e.TextContent.Trim())), row.Children[1].TextContent];
    }

    [Fact]
    public void The_set_by_column_replaces_the_status_column()
    {
        _settings.View = new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.Cases,
            [Setting(ConfigurationKeys.CaseStalledAfterDays, null, "30", SettingSource.Default, SettingStatus.Default)])], []);
        var page = _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();

        Assert.Equal(["Setting", "Value", "Set by", "Actions"], page.FindAll("thead th").Select(th => th.TextContent.Trim()));
    }

    [Theory]
    [InlineData(Permissions.JurisdictionSettings, 1)]
    [InlineData(Permissions.AdminConfig, 0)]
    public void Only_a_region_administrator_is_pointed_to_the_regions_page(string permission, int links)
    {
        _user.Permissions = [permission];
        _settings.View = new AgencySettingsView("TX", [], []);

        var page = _context.Render<Modules.Records.UI.Pages.Admin.Configurations>();

        Assert.Equal(links, page.FindAll("a[href='/app/region/settings']").Count);
    }

    [Fact]
    public void An_unset_value_names_the_product_or_the_state_and_carries_no_badge()
    {
        var (product, _) = Split(SetByCell("TX", Setting(ConfigurationKeys.CaseStalledAfterDays, null, "30", SettingSource.Default, SettingStatus.Default)));
        Assert.Equal("Product default", product);

        var (texasDefault, _) = Split(SetByCell("TX", Setting(ConfigurationKeys.CitationFineAlternativesNotice, null,
            StateProfile.TexasCitationFineAlternativesNotice, SettingSource.State, SettingStatus.Default)));
        Assert.Equal("Texas default", texasDefault);
    }

    [Fact]
    public void A_value_that_is_the_states_floor_is_the_states_minimum()
    {
        var (texasMinimum, _) = Split(SetByCell("TX", Setting(ConfigurationKeys.AdultCriminalAge, null, "17", SettingSource.State, SettingStatus.Default,
            atStateMinimum: true)));
        Assert.Equal("Texas minimum", texasMinimum);
    }

    [Fact]
    public void A_stored_value_is_this_agencys_with_its_status_and_who_changed_it()
    {
        var (setBy, value) = Split(SetByCell("TX", Setting(ConfigurationKeys.CaseStalledAfterDays, "14", "14", SettingSource.Agency,
            SettingStatus.Changed, new DateTime(2026, 12, 21, 14, 2, 0, DateTimeKind.Utc), "Pat Doe")));
        Assert.Equal("This agency Changed", Squeeze(setBy));
        Assert.Contains("Changed 2026-12-21 14:02 by Pat Doe", value, StringComparison.Ordinal);

        var (unnamed, unnamedValue) = Split(SetByCell("TX", Setting(ConfigurationKeys.CaseStalledAfterDays, "14", "14", SettingSource.Agency,
            SettingStatus.SetToDefault, new DateTime(2026, 12, 21, 14, 2, 0, DateTimeKind.Utc))));
        Assert.Equal("This agency Pinned to default", Squeeze(unnamed));
        Assert.DoesNotContain(" by ", unnamedValue, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_stored_value_shows_what_is_used_instead()
    {
        var (setBy, _) = Split(SetByCell("TX", Setting(ConfigurationKeys.AdultCriminalAge, "16", "17", SettingSource.State, SettingStatus.Refused,
            atStateMinimum: true)));
        Assert.Equal("Texas minimum Refused", Squeeze(setBy));
    }

    /// <summary>
    /// Roadmap 3.11 PR 5 (D7, D8): the page says what the region set beside the agency's own, whether it locked it, and that an
    /// own value under a lock is kept but not used; it offers no edit a fixed lock would refuse, and a reset by what it goes to.
    /// </summary>
    [Fact]
    public void A_regions_value_and_its_lock_are_shown_with_what_the_agency_may_still_do()
    {
        const string key = ConfigurationKeys.MustCloseAllArrests;
        var own = Row(Setting(key, "Off", "Off", SettingSource.Agency, SettingStatus.SetToDefault, regionsValue: "On"));
        Assert.Contains("The region's: On", own.Value, StringComparison.Ordinal);
        Assert.Contains("Reset to the region's", own.Actions, StringComparison.Ordinal);
        Assert.Contains("Edit", own.Actions, StringComparison.Ordinal);

        var inherited = Row(Setting(key, null, "On", SettingSource.Region, SettingStatus.Default, regionsValue: "On"));
        Assert.Equal("The region", inherited.SetBy);
        Assert.DoesNotContain("The region's:", inherited.Value, StringComparison.Ordinal);

        var locked = Row(Setting(key, null, "On", SettingSource.Region, SettingStatus.Default, regionsValue: "On", regionLock: RegionLock.Fixed));
        Assert.Equal("The region Locked by the region", locked.SetBy);
        Assert.Equal("The region set this for every agency.", locked.Actions);

        var lockedOut = Row(Setting(key, "Off", "On", SettingSource.Region, SettingStatus.SetToDefault, regionsValue: "On", regionLock: RegionLock.Fixed, lockedOut: true));
        Assert.Contains("Your agency's own value is kept but not used while the region's lock stands: Off", lockedOut.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("Edit", lockedOut.Actions, StringComparison.Ordinal);
        Assert.Contains("Reset to the region's", lockedOut.Actions, StringComparison.Ordinal);
    }

    [Fact]
    public void A_regions_limit_still_lets_the_agency_be_stricter()
    {
        var limit = Row(Setting(ConfigurationKeys.SessionIdleLockMinutes, "10", "10", SettingSource.Agency, SettingStatus.Changed,
            regionsValue: "15", regionLock: RegionLock.Limit));
        Assert.Equal("This agency Region's limit Changed", limit.SetBy);
        Assert.Contains("Edit", limit.Actions, StringComparison.Ordinal);
    }

    private (string SetBy, string Value, string Actions) Row(AgencySettingDto setting)
    {
        _settings.View = new AgencySettingsView("TX", [new AgencySettingAreaDto(SettingAreas.Cases, [setting])], []);
        var row = _context.Render<Modules.Records.UI.Pages.Admin.Configurations>()
            .FindAll("tbody tr").Single(r => r.TextContent.Contains(setting.Key, StringComparison.Ordinal));
        return (Squeeze(string.Join(' ', row.Children[2].QuerySelectorAll("span").Select(e => e.TextContent))), Squeeze(row.Children[1].TextContent),
            Squeeze(row.Children[3].TextContent));
    }

    [Fact]
    public void Another_states_agency_sees_its_own_state_named()
    {
        // Texas first, any state: the page names the agency's own state, never Texas.
        var (setBy, _) = Split(SetByCell("OK", Setting(ConfigurationKeys.CaseStalledAfterDays, null, "30", SettingSource.State, SettingStatus.Default)));
        Assert.Equal("Oklahoma default", setBy);
    }

    private static (string SetBy, string Value) Split(string[] cells) => (cells[0], cells[1]);

    private static string Squeeze(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
