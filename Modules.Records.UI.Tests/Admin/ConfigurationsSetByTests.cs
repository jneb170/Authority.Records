using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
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

    public ConfigurationsSetByTests()
    {
        _context.Services.AddSingleton<IAgencyConfigurationService>(_settings);
        _context.Services.AddSingleton<IAgencyClock>(new Fakes.FakeClock());
        _context.Services.AddSingleton<IAgencyStateService>(new Fakes.TexasAgency());
        _context.Services.AddSingleton<ISender>(new Fakes.NoLogoSender());
    }

    public void Dispose() => _context.Dispose();

    private static AgencySettingDto Setting(
        string key, string? stored, string? effective, SettingSource source, SettingStatus status,
        DateTime? changedAtUtc = null, string? changedBy = null, bool atStateMinimum = false)
    {
        var d = SettingsCatalog.Get(key);
        return new AgencySettingDto(d.Key, d.Title, d.Description, d.Kind, d.MinimumFor(StateProfile.Texas), d.Maximum, null,
            d.AllowedValues, null, d.Required, CanChange: true, d.Default(StateProfile.Texas), d.UnsetMeans, stored, effective,
            status, null, changedAtUtc, source, atStateMinimum, changedBy);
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
