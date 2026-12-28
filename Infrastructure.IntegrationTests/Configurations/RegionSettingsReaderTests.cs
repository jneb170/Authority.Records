using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 4a: the seven values a region holds, through the real pipeline and the real <c>AppDbContext</c>. Each
/// one's reader answers from the region's row, for every agency of the region and for no other region, with an agency's own
/// over it where PR 5 lets it hold one. What changes them is <c>RegionSettingCommandTests</c>' to show.
/// </summary>
public sealed class RegionSettingsReaderTests : MasterIndexHarness
{
    private readonly Guid _otherRegion = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();

    // ---- Each value's reader ----

    /// <summary>
    /// The region's shortcuts are what every agency's officers press, typed as they were (one here is a browser's own key,
    /// saved before shortcuts had rules); a person's own is laid over them; another region's never show.
    /// </summary>
    [Fact]
    public async Task The_shortcuts_are_the_regions_for_each_agency_with_a_persons_own_over_them()
    {
        ActAs(UserA, AgencyA);
        Assert.Equal(ClientHotkeysDto.Default, await ShortcutsAsync());

        await StoreRegionAsync(_otherRegion, (ConfigurationKeys.HotkeyNew, "Alt+1"), (ConfigurationKeys.HotkeySave, "Alt+2"));
        Assert.Equal(ClientHotkeysDto.Default, await ShortcutsAsync());

        await StoreRegionAsync(JurisdictionId,
            (ConfigurationKeys.HotkeyNew, "Ctrl+N"), (ConfigurationKeys.HotkeyModify, "F4"),
            (ConfigurationKeys.HotkeySave, "Alt+G"), (ConfigurationKeys.HotkeyRelease, "Alt+Q"));
        var regions = new ClientHotkeysDto("Ctrl+N", "F4", "Alt+G", "Alt+Q");
        foreach (var (user, agency) in new[] { (UserA, AgencyA), (UserB, AgencyB), (UserB, Guid.Empty) })
        {
            ActAs(user, agency);
            Assert.Equal(regions, await ShortcutsAsync());
        }

        ActAs(UserB, AgencyB);
        var mine = await Send(new SetMySettingsCommand([new MySettingChange(ConfigurationKeys.HotkeySave, "Alt+J")]));
        var save = mine.Settings.Single(s => s.Key == ConfigurationKeys.HotkeySave);
        Assert.Equal(("Alt+J", "Alt+G", SettingSource.Region), (save.Value, save.InheritedValue, save.InheritedSource));
        Assert.Equal(regions with { Save = "Alt+J" }, await ShortcutsAsync());
        ActAs(UserA, AgencyA);
        Assert.Equal(regions, await ShortcutsAsync());
    }

    [Fact]
    public async Task Name_linking_is_the_regions_for_each_agency()
    {
        ActAs(UserA, AgencyA);
        await StoreRegionAsync(_otherRegion, (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"));
        Assert.False(await LinksAsync());

        await StoreRegionAsync(JurisdictionId, (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"));
        Assert.True(await LinksAsync());
        ActAs(UserB, AgencyB);
        Assert.True(await LinksAsync());
    }

    /// <summary>
    /// The close rules are read for the region and the agency of the record that is closed, whoever is signed in, so both
    /// regions are asked for here by one user.
    /// </summary>
    [Theory]
    [InlineData(ConfigurationKeys.MustCloseAllArrests)]
    [InlineData(ConfigurationKeys.MustCloseAllCitations)]
    public async Task A_close_rule_is_the_records_own_regions(string key)
    {
        ActAs(UserA, AgencyA);
        Assert.False(IsOn(key, JurisdictionId, AgencyA));

        await StoreRegionAsync(_otherRegion, (key, "On"));
        Assert.False(IsOn(key, JurisdictionId, AgencyA));
        Assert.True(IsOn(key, _otherRegion, AgencyA));

        // Each rule is its own: the other one stays off.
        var otherKey = key == ConfigurationKeys.MustCloseAllArrests ? ConfigurationKeys.MustCloseAllCitations : ConfigurationKeys.MustCloseAllArrests;
        Assert.False(IsOn(otherKey, _otherRegion, AgencyA));

        // A value the region took away, and one no reader takes, are no value.
        await using (var db = CreateDb())
        {
            (await RegionRows(db, _otherRegion).SingleAsync()).SoftDelete(UserA);
            await db.SaveChangesAsync();
        }
        Assert.False(IsOn(key, _otherRegion, AgencyA));
        await StoreRegionAsync(JurisdictionId, (key, "maybe"));
        Assert.False(IsOn(key, JurisdictionId, AgencyA));
    }

    /// <summary>
    /// D15: name linking is the region's alone, and the citation close rule waits until citations can be closed, so nobody can set
    /// either for an agency. A row under an agency all the same (a hand edit of the table) changes nothing for it, is not on
    /// its settings page, and does not leave with its export.
    /// </summary>
    [Fact]
    public async Task An_agencys_row_under_a_value_it_may_not_hold_is_neither_read_shown_nor_exported()
    {
        ActAs(UserA, AgencyA);
        var keys = SettingsCatalog.All.Where(d => !SettingLayerRules.HeldByAgency(d)).Select(d => d.Key).ToList();
        var lists = ListSettings.All.SelectMany(l => l.FilterKey is null ? [l.ColumnsKey] : new[] { l.ColumnsKey, l.FilterKey }).ToList();
        Assert.Equal(
            [ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, ConfigurationKeys.Density, ConfigurationKeys.MustCloseAllCitations, ConfigurationKeys.Theme],
            keys.Except(lists).Order(StringComparer.Ordinal));
        Assert.Empty(lists.Except(keys));
        await using (var db = CreateDb())
        {
            // A value each could have, so that only whose row it is keeps it out of use.
            var stray = new Dictionary<string, string> { [ConfigurationKeys.Theme] = "dark", [ConfigurationKeys.Density] = "compact" };
            foreach (var list in ListSettings.All)
            {
                stray[list.ColumnsKey] = list.Columns[0].Code;
                if (list.FilterKey is not null)
                    stray[list.FilterKey] = list.Filters![1].Code;
            }

            db.AgencyConfigurations.AddRange(keys.Select(k =>
                new AgencyConfiguration(JurisdictionId, AgencyA, k, stray.GetValueOrDefault(k, "On"))));
            await db.SaveChangesAsync();
        }

        Assert.False(await LinksAsync());
        Assert.False(IsOn(ConfigurationKeys.MustCloseAllCitations, JurisdictionId, AgencyA));
        Assert.All((await Send(new GetMySettingsQuery())).Settings, s => Assert.Equal(SettingSource.Default, s.Source));

        var shown = await Send(new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsQuery());
        Assert.DoesNotContain(shown.Areas.SelectMany(a => a.Settings), s => keys.Contains(s.Key));
        var exported = await Send(new ExportAgencyConfigurationQuery());
        Assert.DoesNotContain(exported.Settings!, s => keys.Contains(s.Key));
    }

    /// <summary>
    /// The others an agency may now hold: its own value is used over its region's, by its people alone, until the region
    /// locks its own. The agency's row is kept under the lock and used again when it is lifted (D7).
    /// </summary>
    [Fact]
    public async Task An_agencys_own_value_is_used_over_its_regions_until_the_region_locks_it()
    {
        await StoreRegionAsync(JurisdictionId, (ConfigurationKeys.HotkeySave, "Alt+G"), (ConfigurationKeys.MustCloseAllArrests, "On"));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.AddRange(
                new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.HotkeySave, "Alt+J"),
                new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.MustCloseAllArrests, "Off"));
            await db.SaveChangesAsync();
        }

        foreach (var (locked, save, closes) in new[] { (false, "Alt+J", false), (true, "Alt+G", true), (false, "Alt+J", false) })
        {
            await using (var db = CreateDb())
            {
                foreach (var row in await RegionRows(db, JurisdictionId).ToListAsync())
                    row.SetValue(row.Value, locked, UserB);
                await db.SaveChangesAsync();
            }
            ActAs(UserA, AgencyA);
            Assert.Equal(save, (await ShortcutsAsync()).Save);
            Assert.Equal(closes, IsOn(ConfigurationKeys.MustCloseAllArrests, JurisdictionId, AgencyA));
            ActAs(UserB, AgencyB);
            Assert.Equal("Alt+G", (await ShortcutsAsync()).Save);
            Assert.True(IsOn(ConfigurationKeys.MustCloseAllArrests, JurisdictionId, AgencyB));
        }
    }

    /// <summary>
    /// A read that names an agency of any jurisdiction does not know its region, so it refuses a value the region may hold
    /// instead of answering as if there were none; a read of the user's own agency answers.
    /// </summary>
    [Fact]
    public async Task A_read_that_does_not_know_the_region_refuses_the_regions_values()
    {
        await StoreRegionAsync(JurisdictionId, (ConfigurationKeys.MustCloseAllArrests, "On"));
        await using var db = CreateDb();

        foreach (var settings in new[]
                 {
                     await AgencySettings.ReadAsync(db, AgencyA, anyJurisdiction: true, CancellationToken.None),
                     AgencySettings.Read(db, AgencyA, anyJurisdiction: true),
                 })
        {
            var refused = Assert.Throws<InvalidOperationException>(() => settings.Effective(ConfigurationKeys.MustCloseAllArrests));
            Assert.Contains("which region", refused.Message, StringComparison.Ordinal);
            Assert.Equal(30, settings.EffectiveInt(ConfigurationKeys.CaseStalledAfterDays));
        }

        Assert.Equal("On", (await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None)).Effective(ConfigurationKeys.MustCloseAllArrests));
        Assert.Equal("On", AgencySettings.Read(db, AgencyA).Effective(ConfigurationKeys.MustCloseAllArrests));
    }

    // ---- Support ----

    private bool IsOn(string key, Guid jurisdiction, Guid agency)
    {
        using var scope = Provider.CreateScope();
        var rules = scope.ServiceProvider.GetRequiredService<IJurisdictionRulesService>();
        return key == ConfigurationKeys.MustCloseAllArrests ? rules.MustCloseAllArrests(jurisdiction, agency) : rules.MustCloseAllCitations(jurisdiction, agency);
    }

    /// <summary>The keys the person acting presses, as the screens are given them.</summary>
    private async Task<ClientHotkeysDto> ShortcutsAsync() => (await Send(new GetClientSettingsQuery())).Hotkeys;

    private async Task<bool> LinksAsync() => (await Send(new GetNameIndexSettingsQuery())).AutoLinkOnDefinitiveIdentifier;

    private async Task StoreRegionAsync(Guid jurisdiction, params (string Key, string Value)[] values)
    {
        await using var db = CreateDb();
        db.JurisdictionSettings.AddRange(values.Select(v => new JurisdictionSetting(jurisdiction, v.Key, v.Value)));
        await db.SaveChangesAsync();
    }

    private static IQueryable<JurisdictionSetting> RegionRows(IApplicationDbContext db, Guid jurisdiction) =>
        db.JurisdictionSettings.IgnoreQueryFilters().Where(s => s.JurisdictionId == jurisdiction);

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
