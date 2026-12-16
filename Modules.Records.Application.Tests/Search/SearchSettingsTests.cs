using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Search;

/// <summary>Roadmap 1.14, D19: the search's two settings, in their own area, with their defaults and ranges.</summary>
public sealed class SearchSettingsTests
{
    [Fact]
    public void The_two_settings_are_in_the_search_area_with_their_defaults()
    {
        Assert.Contains(SettingAreas.Search, SettingAreas.All);
        var keys = SettingsCatalog.All.Where(d => d.Area == SettingAreas.Search).Select(d => d.Key).ToList();
        Assert.Equal([ConfigurationKeys.SearchResultsPerGroup, ConfigurationKeys.SearchSoundsLike], keys);

        Assert.Equal("10", SettingsCatalog.Get(ConfigurationKeys.SearchResultsPerGroup).Default(StateProfile.Texas));
        Assert.Equal(SearchSettings.On, SettingsCatalog.Get(ConfigurationKeys.SearchSoundsLike).Default(StateProfile.Texas));
        // Neither follows the state: no law fixes them.
        Assert.Equal("10", SettingsCatalog.Get(ConfigurationKeys.SearchResultsPerGroup).Default(new StateProfile("OK")));
        Assert.Equal(SearchSettings.On, SettingsCatalog.Get(ConfigurationKeys.SearchSoundsLike).Default(new StateProfile("OK")));
        Assert.All(keys, k => Assert.Equal(Permissions.AdminConfig, SettingsCatalog.Get(k).Permission));
    }

    [Theory]
    [InlineData(ConfigurationKeys.SearchResultsPerGroup, "5", true)]
    [InlineData(ConfigurationKeys.SearchResultsPerGroup, "50", true)]
    [InlineData(ConfigurationKeys.SearchResultsPerGroup, "4", false)]
    [InlineData(ConfigurationKeys.SearchResultsPerGroup, "51", false)]
    [InlineData(ConfigurationKeys.SearchResultsPerGroup, "ten", false)]
    [InlineData(ConfigurationKeys.SearchSoundsLike, "On", true)]
    [InlineData(ConfigurationKeys.SearchSoundsLike, "off", true)]
    [InlineData(ConfigurationKeys.SearchSoundsLike, "Maybe", false)]
    public void Each_takes_its_allowed_values(string key, string value, bool accepted) =>
        Assert.Equal(accepted, SettingsCatalog.Get(key).Validate(value) is null);

    [Fact]
    public void A_stored_value_is_what_the_search_uses()
    {
        var settings = AgencySettings.From([new StoredSetting(ConfigurationKeys.SearchResultsPerGroup, "25", null)]);
        Assert.Equal(25, settings.EffectiveInt(ConfigurationKeys.SearchResultsPerGroup));
        Assert.Equal(SearchSettings.On, settings.Effective(ConfigurationKeys.SearchSoundsLike));
    }
}
