using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;
using Modules.Records.Application.Configurations.Commands.UpdateNameAutoLinking;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 4a: the seven values a region holds, through the real pipeline and the real <c>AppDbContext</c>. Each
/// one's reader answers from the region's row, for every agency of the region and for no other region; the pages that change
/// them write the row and, until PR 4b, the old column in the same save; and an agency still holds none of them (D15).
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
        Assert.Equal(ClientHotkeysDto.Default, (await Send(new GetMyHotkeysQuery())).Agency);

        await StoreRegionAsync(_otherRegion, (ConfigurationKeys.HotkeyNew, "Alt+1"), (ConfigurationKeys.HotkeySave, "Alt+2"));
        Assert.Equal(ClientHotkeysDto.Default, (await Send(new GetMyHotkeysQuery())).Agency);

        await StoreRegionAsync(JurisdictionId,
            (ConfigurationKeys.HotkeyNew, "Ctrl+N"), (ConfigurationKeys.HotkeyModify, "F4"),
            (ConfigurationKeys.HotkeySave, "Alt+G"), (ConfigurationKeys.HotkeyRelease, "Alt+Q"));
        var regions = new ClientHotkeysDto("Ctrl+N", "F4", "Alt+G", "Alt+Q");
        foreach (var (user, agency) in new[] { (UserA, AgencyA), (UserB, AgencyB), (UserB, Guid.Empty) })
        {
            ActAs(user, agency);
            Assert.Equal(regions, (await Send(new GetMyHotkeysQuery())).Agency);
            Assert.Equal(regions, (await Send(new GetClientSettingsQuery())).Hotkeys);
        }

        ActAs(UserB, AgencyB);
        var mine = await Send(new SetMyHotkeysCommand(null, null, "Alt+J", null));
        Assert.Equal((regions, regions with { Save = "Alt+J" }), (mine.Agency, mine.Effective));
        Assert.Equal(regions with { Save = "Alt+J" }, (await Send(new GetClientSettingsQuery())).Hotkeys);
        ActAs(UserA, AgencyA);
        Assert.Equal(regions, (await Send(new GetMyHotkeysQuery())).Effective);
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
    /// D15: nobody can set one of these for an agency yet, so a row under an agency all the same (a hand edit of the table)
    /// changes nothing for it, is not on its settings page, and does not leave with its export.
    /// </summary>
    [Fact]
    public async Task An_agencys_row_under_a_region_value_is_neither_read_shown_nor_exported()
    {
        ActAs(UserA, AgencyA);
        var keys = SettingsCatalog.All.Where(d => !SettingLayerRules.HeldByAgency(d)).Select(d => d.Key).ToList();
        Assert.Equal(7, keys.Count);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.AddRange(keys.Select(k =>
                new AgencyConfiguration(JurisdictionId, AgencyA, k, k.StartsWith("Hotkey", StringComparison.Ordinal) ? "Alt+Z" : "On")));
            await db.SaveChangesAsync();
        }

        Assert.Equal(ClientHotkeysDto.Default, (await Send(new GetMyHotkeysQuery())).Agency);
        Assert.False(await LinksAsync());
        Assert.False(IsOn(ConfigurationKeys.MustCloseAllArrests, JurisdictionId, AgencyA));
        Assert.False(IsOn(ConfigurationKeys.MustCloseAllCitations, JurisdictionId, AgencyA));

        var shown = await Send(new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsQuery());
        Assert.DoesNotContain(shown.Areas.SelectMany(a => a.Settings), s => keys.Contains(s.Key));
        var exported = await Send(new ExportAgencyConfigurationQuery());
        Assert.DoesNotContain(exported.Settings!, s => keys.Contains(s.Key));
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

    // ---- The pages that change them (D14: both stores until PR 4b) ----

    [Fact]
    public async Task Saving_the_shortcuts_writes_the_rows_and_the_old_columns_in_one_save()
    {
        ActAs(UserA, AgencyA);
        await Send(new UpdateJurisdictionHotkeysCommand(" Alt+B ", null, "Ctrl+Shift+S", "Escape"));

        // Only what differs from the application's default is a row; the column keeps what was typed, as it always has.
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B"), (ConfigurationKeys.HotkeySave, "Ctrl+Shift+S")], await LiveRowsAsync());
        var column = await ColumnsAsync();
        Assert.Equal(("Alt+B", null, "Ctrl+Shift+S", "Escape"), (column.HotkeyNew, column.HotkeyModify, column.HotkeySave, column.HotkeyRelease));
        Assert.Equal(new ClientHotkeysDto("Alt+B", "F2", "Ctrl+Shift+S", "Escape"), (await Send(new GetMyHotkeysQuery())).Agency);
        Assert.Equal(["Keyboard shortcuts changed: New, Save, Release."], await MessagesAsync("JurisdictionHotkeysChanged"));

        // Saved again unchanged, the default named in full included: nothing changed, so no row says so.
        await Send(new UpdateJurisdictionHotkeysCommand("Alt+B", null, "Ctrl+Shift+S", "Escape"));
        Assert.Single(await MessagesAsync("JurisdictionHotkeysChanged"));

        // Taken away, and set again: the same row each time, since the unique index still holds it.
        var ids = await RowIdsAsync();
        await Send(new UpdateJurisdictionHotkeysCommand(null, null, null, null));
        Assert.Empty(await LiveRowsAsync());
        Assert.Equal(ClientHotkeysDto.Default, (await Send(new GetMyHotkeysQuery())).Agency);
        await Send(new UpdateJurisdictionHotkeysCommand("Alt+B", null, "Alt+G", null));
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B"), (ConfigurationKeys.HotkeySave, "Alt+G")], await LiveRowsAsync());
        Assert.Equal(ids, await RowIdsAsync());
    }

    [Fact]
    public async Task A_shortcut_longer_than_a_setting_may_be_is_refused_on_its_field()
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new UpdateJurisdictionHotkeysCommand(null, null, new string('x', ConfigurationKeys.MaxValueLength + 1), null)));

        Assert.Equal(nameof(UpdateJurisdictionHotkeysCommand.HotkeySave), Assert.Single(refused.Errors).PropertyName);
        Assert.Empty(await RowIdsAsync());
    }

    [Fact]
    public async Task Switching_name_linking_writes_the_row_and_the_old_column_in_one_save()
    {
        ActAs(UserA, AgencyA);
        await Send(new UpdateNameAutoLinkingCommand(true));
        Assert.Equal([(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On")], await LiveRowsAsync());
        Assert.True((await ColumnsAsync()).AutoLinkNamesOnDefinitiveIdentifier);
        Assert.True(await LinksAsync());

        await Send(new UpdateNameAutoLinkingCommand(true));
        Assert.Single(await MessagesAsync("NameAutoLinkingChanged"));

        await Send(new UpdateNameAutoLinkingCommand(false));
        Assert.Empty(await LiveRowsAsync());
        Assert.False((await ColumnsAsync()).AutoLinkNamesOnDefinitiveIdentifier);
        Assert.False(await LinksAsync());
        Assert.Equal(2, (await MessagesAsync("NameAutoLinkingChanged")).Count);
    }

    /// <summary>
    /// The pages' writer looks past the jurisdiction filter (the start-up copy has no signed-in user), so it must name its
    /// own region: a save, whether it sets a value or takes one away, leaves another region's row of the same key alone.
    /// </summary>
    [Fact]
    public async Task A_save_leaves_another_regions_rows_alone()
    {
        ActAs(UserA, AgencyA);
        await StoreRegionAsync(_otherRegion, (ConfigurationKeys.HotkeySave, "Alt+2"), (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"));
        var before = await OthersAsync();
        Assert.Equal([(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On", false), (ConfigurationKeys.HotkeySave, "Alt+2", false)], before);

        await Send(new UpdateNameAutoLinkingCommand(false));
        await Send(new UpdateJurisdictionHotkeysCommand(null, null, null, null));
        Assert.Equal(before, await OthersAsync());

        await Send(new UpdateNameAutoLinkingCommand(true));
        await Send(new UpdateJurisdictionHotkeysCommand(null, null, "Alt+G", null));
        Assert.Equal(before, await OthersAsync());
        Assert.Equal([(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"), (ConfigurationKeys.HotkeySave, "Alt+G")], await LiveRowsAsync());

        async Task<List<(string, string, bool)>> OthersAsync()
        {
            await using var db = CreateDb();
            return (await RegionRows(db, _otherRegion).AsNoTracking().ToListAsync())
                .Select(s => (s.Key, s.Value, s.IsDeleted)).OrderBy(s => s.Key, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Two administrators of one region save at the same moment: the first save of a value (both add the row), then a change
    /// of it (both hold the same version). The second is told so, and the first one's value stays.
    /// </summary>
    [Fact]
    public async Task The_second_of_two_saves_at_once_is_told_and_changes_nothing()
    {
        ActAs(UserA, AgencyA);
        foreach (var (first, second) in new[] { ("Alt+G", "Alt+J"), ("Alt+K", "Alt+L") })
        {
            await using var one = CreateDb();
            await using var two = CreateDb();
            var rowsOne = await RegionSettingRows.LoadAsync(one, JurisdictionId, [ConfigurationKeys.HotkeySave], CancellationToken.None);
            var rowsTwo = await RegionSettingRows.LoadAsync(two, JurisdictionId, [ConfigurationKeys.HotkeySave], CancellationToken.None);
            rowsOne.Set(ConfigurationKeys.HotkeySave, first, UserA);
            rowsTwo.Set(ConfigurationKeys.HotkeySave, second, UserB);

            await rowsOne.SaveAsync(CancellationToken.None);
            var refused = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => rowsTwo.SaveAsync(CancellationToken.None));

            Assert.StartsWith("Someone else changed these settings", refused.Message, StringComparison.Ordinal);
            Assert.Equal([(ConfigurationKeys.HotkeySave, first)], await LiveRowsAsync());
        }
    }

    /// <summary>A save that fails for another reason (here, a table that takes no row) is not called someone else's change.</summary>
    [Fact]
    public async Task A_save_that_fails_for_another_reason_keeps_its_own_error()
    {
        ActAs(UserA, AgencyA);
        await using var db = CreateDb();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER TakesNoRow BEFORE INSERT ON JurisdictionSettings BEGIN SELECT RAISE(ABORT, 'no room'); END");
        var rows = await RegionSettingRows.LoadAsync(db, JurisdictionId, [ConfigurationKeys.HotkeySave], CancellationToken.None);
        rows.Set(ConfigurationKeys.HotkeySave, "Alt+G", UserA);

        var failed = await Assert.ThrowsAsync<DbUpdateException>(() => rows.SaveAsync(CancellationToken.None));

        Assert.Contains("no room", failed.InnerException!.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// After a rollback the previous image changes the columns alone, and the copy does not run again. The pages then show
    /// what is in use, the rows; the change is made again there, and it is recorded and puts the two stores together.
    /// </summary>
    [Fact]
    public async Task A_change_made_on_the_previous_image_is_made_again_on_its_page()
    {
        ActAs(UserA, AgencyA);
        await using (var db = CreateDb())
        {
            var config = new JurisdictionConfiguration(JurisdictionId, false, false);
            config.SetNameAutoLinking(true);
            config.UpdateHotkeys(null, null, "Alt+G", null);
            db.JurisdictionConfigurations.Add(config);
            await db.SaveChangesAsync();
        }
        Assert.False(await LinksAsync());
        Assert.Equal(ClientHotkeysDto.Default, (await Send(new GetMyHotkeysQuery())).Agency);

        // Left off: nothing changes for anyone, so nothing is recorded, and the column follows.
        await Send(new UpdateNameAutoLinkingCommand(false));
        Assert.Empty(await MessagesAsync("NameAutoLinkingChanged"));
        Assert.False((await ColumnsAsync()).AutoLinkNamesOnDefinitiveIdentifier);

        await Send(new UpdateNameAutoLinkingCommand(true));
        Assert.Single(await MessagesAsync("NameAutoLinkingChanged"));
        await Send(new UpdateJurisdictionHotkeysCommand(null, null, "Alt+G", null));
        Assert.Equal(["Keyboard shortcuts changed: Save."], await MessagesAsync("JurisdictionHotkeysChanged"));
        Assert.Equal([(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"), (ConfigurationKeys.HotkeySave, "Alt+G")], await LiveRowsAsync());
    }

    // ---- Support ----

    private bool IsOn(string key, Guid jurisdiction, Guid agency)
    {
        using var scope = Provider.CreateScope();
        var rules = scope.ServiceProvider.GetRequiredService<IJurisdictionRulesService>();
        return key == ConfigurationKeys.MustCloseAllArrests ? rules.MustCloseAllArrests(jurisdiction, agency) : rules.MustCloseAllCitations(jurisdiction, agency);
    }

    private async Task<bool> LinksAsync() => (await Send(new GetNameIndexSettingsQuery())).AutoLinkOnDefinitiveIdentifier;

    private async Task StoreRegionAsync(Guid jurisdiction, params (string Key, string Value)[] values)
    {
        await using var db = CreateDb();
        db.JurisdictionSettings.AddRange(values.Select(v => new JurisdictionSetting(jurisdiction, v.Key, v.Value)));
        await db.SaveChangesAsync();
    }

    private static IQueryable<JurisdictionSetting> RegionRows(IApplicationDbContext db, Guid jurisdiction) =>
        db.JurisdictionSettings.IgnoreQueryFilters().Where(s => s.JurisdictionId == jurisdiction);

    private async Task<List<(string Key, string Value)>> LiveRowsAsync()
    {
        await using var db = CreateDb();
        return (await RegionRows(db, JurisdictionId).AsNoTracking().Where(s => !s.IsDeleted).ToListAsync())
            .Select(s => (s.Key, s.Value)).OrderBy(s => s.Key, StringComparer.Ordinal).ToList();
    }

    private async Task<List<Guid>> RowIdsAsync()
    {
        await using var db = CreateDb();
        return (await RegionRows(db, JurisdictionId).Select(s => s.Id).ToListAsync()).Order().ToList();
    }

    private async Task<JurisdictionConfiguration> ColumnsAsync()
    {
        await using var db = CreateDb();
        return await db.JurisdictionConfigurations.AsNoTracking().SingleAsync(c => c.JurisdictionId == JurisdictionId);
    }

    private async Task<List<string>> MessagesAsync(string eventType)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.EventType == eventType)
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
