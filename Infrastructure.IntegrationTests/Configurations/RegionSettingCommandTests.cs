using System.Text.Encodings.Web;
using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 5: the region's own settings, through the real pipeline and the real <c>AppDbContext</c>. A jurisdiction
/// administrator sets, locks and takes away a value every agency starts from; an agency's own row is never changed by it; a
/// security limit only tightens; and each change is one row every agency of the region can read, with counts and no names.
/// </summary>
public sealed class RegionSettingCommandTests : MasterIndexHarness
{
    private const string Save = ConfigurationKeys.HotkeySave;
    private const string Closes = ConfigurationKeys.MustCloseAllArrests;
    private const string Links = ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier;
    private const string Idle = ConfigurationKeys.SessionIdleLockMinutes;

    /// <summary>"+" as it is written, where the default writes an escape that no search for a shortcut would find.</summary>
    private static readonly JsonSerializerOptions AsWritten = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Guid _otherRegion = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();

    // ---- Who may ----

    /// <summary>D15: an agency's Admin changes their own agency's settings, never what the other agencies of the region start from.</summary>
    [Fact]
    public async Task An_agencys_admin_holds_none_of_the_regions_requests()
    {
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRegionSettingCommand(Closes, "On", false)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ResetRegionSettingCommand(Closes)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetRegionSettingsQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PreviewRegionSettingQuery(Closes, "On", true)));
        Assert.Empty(await RowsAsync());
    }

    // ---- Set, lock and reset ----

    [Fact]
    public async Task A_value_is_every_agencys_until_it_has_its_own_and_a_lock_puts_its_own_aside()
    {
        await SetAsync(Closes, "On", locked: false);
        Assert.Equal([(Closes, "On", false)], await RowsAsync());
        Assert.Equal((SettingSource.Region, "On"), await InUseAsync(AgencyA, Closes));

        await SetAgencyAsync(AgencyB, Closes, "Off");
        Assert.Equal((SettingSource.Agency, "Off"), await InUseAsync(AgencyB, Closes));

        await SetAsync(Closes, "On", locked: true);
        Assert.Equal((SettingSource.Region, "On"), await InUseAsync(AgencyB, Closes));
        // The agency's page says so, and keeps showing what it stored (D7).
        var row = await SettingAsync(AgencyB, Closes);
        Assert.Equal(("Off", true, RegionLock.Fixed, "On", SettingSource.Region),
            (row.StoredValue, row.StoredValueLockedOut, row.RegionLock, row.InheritedValue, row.InheritedSource));

        // A save under the lock is refused with the reason, not stored where nobody would see it work.
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetAgencyAsync(AgencyA, Closes, "Off"));
        Assert.Contains("locked", refused.Message, StringComparison.OrdinalIgnoreCase);

        await SetAsync(Closes, "On", locked: false);
        Assert.Equal((SettingSource.Agency, "Off"), await InUseAsync(AgencyB, Closes));

        await ResetAsync(Closes);
        Assert.Empty(await RowsAsync());
        Assert.Equal((SettingSource.Default, "Off"), await InUseAsync(AgencyA, Closes));
        Assert.Equal((SettingSource.Agency, "Off"), await InUseAsync(AgencyB, Closes));
    }

    /// <summary>
    /// D36: a region stores only what differs from the product's default, except a default it locked. Lifting that lock leaves
    /// nothing to store.
    /// </summary>
    [Fact]
    public async Task A_region_may_lock_the_products_default()
    {
        await SetAsync(Closes, "Off", locked: false);
        Assert.Empty(await RowsAsync());
        Assert.Empty(await ChangesAsync());

        await SetAgencyAsync(AgencyA, Closes, "On");
        await SetAsync(Closes, "Off", locked: true);
        Assert.Equal([(Closes, "Off", true)], await RowsAsync());
        Assert.Equal((SettingSource.Region, "Off"), await InUseAsync(AgencyA, Closes));

        await SetAsync(Closes, "Off", locked: false);
        Assert.Empty(await RowsAsync());
        Assert.Equal((SettingSource.Agency, "On"), await InUseAsync(AgencyA, Closes));
        Assert.Equal(2, (await ChangesAsync()).Count);
    }

    /// <summary>D8: a region only tightens a security limit. Its lock is a limit, so a stricter agency stays stricter.</summary>
    [Theory]
    // Region 15 locked: an agency's 10 is stricter and stays; 20 is looser and is put aside; 15 is the region's.
    [InlineData("15", true, "10", "10", SettingSource.Agency)]
    [InlineData("15", true, "20", "15", SettingSource.Region)]
    [InlineData("15", true, "15", "15", SettingSource.Agency)]
    // Not locked: the region's is where an agency starts, and it may choose either way.
    [InlineData("15", false, "20", "20", SettingSource.Agency)]
    [InlineData("15", false, null, "15", SettingSource.Region)]
    public async Task A_limit_locked_by_the_region_keeps_a_stricter_agencys_own(
        string regions, bool locked, string? agencys, string inUse, SettingSource source)
    {
        if (agencys is not null)
            await SetAgencyAsync(AgencyA, Idle, agencys);
        await SetAsync(Idle, regions, locked);

        Assert.Equal((source, inUse), await InUseAsync(AgencyA, Idle));
        Assert.Equal(locked ? RegionLock.Limit : RegionLock.None, (await SettingAsync(AgencyA, Idle)).RegionLock);
    }

    [Fact]
    public async Task Under_a_locked_limit_an_agency_may_save_a_stricter_value_and_no_looser_one()
    {
        await SetAsync(Idle, "15", locked: true);

        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetAgencyAsync(AgencyA, Idle, "20"));
        Assert.Contains("15", refused.Message, StringComparison.Ordinal);
        await SetAgencyAsync(AgencyA, Idle, "10");
        Assert.Equal((SettingSource.Agency, "10"), await InUseAsync(AgencyA, Idle));
    }

    [Theory]
    [InlineData("AgencyState", "OK", "Key")] // an agency's own
    [InlineData("NoSuchSetting", "On", "Key")]
    [InlineData(ConfigurationKeys.Theme, "dark", "Key")] // a person's own
    [InlineData(ConfigurationKeys.MustCloseAllCitations, "On", "Key")] // held back
    [InlineData(Closes, "Perhaps", "Value")]
    [InlineData(Idle, "31", "Value")] // looser than the product allows anyone
    [InlineData(Save, "Ctrl+S", "Value")] // the browser's own
    [InlineData(Save, "F2", "Value")] // Modify's
    public async Task A_setting_that_is_not_a_regions_or_a_value_its_rules_refuse_is_refused_on_its_field(string key, string value, string field)
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetAsync(key, value, locked: false));
        Assert.Equal(field, Assert.Single(refused.Errors).PropertyName);
        if (value != "F2")
            Assert.Equal(field, Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => PreviewAsync(key, value, false))).Errors).PropertyName);
        Assert.Empty(await RowsAsync());
    }

    /// <summary>A request that leaves the lock out must not lift one, and a setting of the region alone has nothing to lock.</summary>
    [Fact]
    public async Task The_lock_is_said_each_time_and_only_where_there_is_something_to_lock()
    {
        await SetAsync(Closes, "On", locked: true);
        var unsaid = await Assert.ThrowsAsync<ValidationException>(() =>
            AsRegionAdminAsync(() => Send(new SetRegionSettingCommand(Closes, "On", null))));
        Assert.Equal("Locked", Assert.Single(unsaid.Errors).PropertyName);
        Assert.Equal([(Closes, "On", true)], await RowsAsync());

        var alone = await Assert.ThrowsAsync<ValidationException>(() => SetAsync(Links, "On", locked: true));
        Assert.Equal("Locked", Assert.Single(alone.Errors).PropertyName);
        await SetAsync(Links, "On", locked: false);
        Assert.Equal((SettingSource.Region, "On"), await InUseAsync(AgencyB, Links));
    }

    /// <summary>
    /// Every agency that chose none has all four of the region's, so two of them may not be the same keys: checked against the
    /// value a reset goes back to as well.
    /// </summary>
    [Fact]
    public async Task Two_of_the_regions_shortcuts_may_not_share_their_keys()
    {
        await SetAsync(ConfigurationKeys.HotkeyModify, "Alt+M", locked: false);
        await SetAsync(Save, "F2", locked: false); // Modify's default, free since Modify moved.

        var refused = await Assert.ThrowsAsync<ValidationException>(() => ResetAsync(ConfigurationKeys.HotkeyModify));
        Assert.Contains("already used for Save", refused.Message, StringComparison.Ordinal);
        Assert.Equal([(ConfigurationKeys.HotkeyModify, "Alt+M", false), (Save, "F2", false)], await RowsAsync());
    }

    // ---- What a change would do, and its row ----

    /// <summary>D7: whose own value stops or resumes, by name, before the lock is placed or lifted; D16: by count, in the row.</summary>
    [Fact]
    public async Task A_lock_says_whose_own_value_stops_and_resumes()
    {
        await SetAgencyAsync(AgencyB, Closes, "Off");
        await SetAsync(Closes, "On", locked: false);

        var placing = await PreviewAsync(Closes, "On", true);
        Assert.Equal(["Birch Police"], placing.OwnValueStops);
        Assert.Empty(placing.OwnValueResumes);
        Assert.Equal((SettingSource.Agency, "Off"), await InUseAsync(AgencyB, Closes)); // a preview changes nothing
        await SetAsync(Closes, "On", locked: true);

        Assert.Equal((RegionValueUse.Inherited, RegionValueUse.OwnLockedOut), await UsesAsync(Closes));
        Assert.Equal(["Birch Police"], (await PreviewAsync(Closes, "On", false)).OwnValueResumes);
        Assert.Equal(["Birch Police"], (await PreviewAsync(Closes, null, null)).OwnValueResumes);
        await ResetAsync(Closes);
        Assert.Equal((RegionValueUse.Inherited, RegionValueUse.Own), await UsesAsync(Closes));

        var changes = await ChangesAsync();
        Assert.Equal(
            [
                "Region setting \"All arrests closed before an incident closes\" changed from the default to On.",
                "Region setting \"All arrests closed before an incident closes\" locked at On. One agency's own value is no longer used.",
                "Region setting \"All arrests closed before an incident closes\" changed from On to the default, and unlocked. One agency's own value is used again.",
            ],
            changes.Select(c => c.Message).Select(m => m.Replace(SettingsCatalog.Get(Closes).Title, "All arrests closed before an incident closes", StringComparison.Ordinal)));
        Assert.All(changes, c =>
        {
            // Every agency of the region reads it (no agency), a rule's change is a warning, and nobody is named in it.
            Assert.Equal((JurisdictionId, (Guid?)null, "Warning"), (c.JurisdictionId!.Value, c.AgencyId, c.Severity));
            Assert.DoesNotContain("Police", c.Message + c.Payload, StringComparison.Ordinal);
        });
        var payload = JsonDocument.Parse(changes[1].Payload).RootElement;
        Assert.Equal((Closes, "On", "On", false, true, 1, 0), (
            payload.GetProperty("Key").GetString(), payload.GetProperty("From").GetString(), payload.GetProperty("To").GetString(),
            payload.GetProperty("WasLocked").GetBoolean(), payload.GetProperty("Locked").GetBoolean(),
            payload.GetProperty("AgenciesOwnValueStopped").GetInt32(), payload.GetProperty("AgenciesOwnValueResumed").GetInt32()));
    }

    /// <summary>A lock on a limit counts only the agencies it puts aside: a stricter one keeps its own.</summary>
    [Fact]
    public async Task A_limits_lock_names_only_the_looser_agencies()
    {
        await SetAgencyAsync(AgencyA, Idle, "10");
        await SetAgencyAsync(AgencyB, Idle, "25");

        Assert.Equal(["Birch Police"], (await PreviewAsync(Idle, "15", true)).OwnValueStops);
        Assert.Empty((await PreviewAsync(Idle, "15", false)).OwnValueStops);
        await SetAsync(Idle, "15", locked: true);
        Assert.Equal((RegionValueUse.Own, RegionValueUse.OwnLockedOut), await UsesAsync(Idle));
        // Tightening further reaches the first one too.
        Assert.Equal(["Alder Police"], (await PreviewAsync(Idle, "5", true)).OwnValueStops);
    }

    /// <summary>
    /// A stored value the rules now refuse is out of use for that, not for the lock, and lifting the lock would not bring it
    /// back: it is not counted among the values a lock keeps.
    /// </summary>
    [Fact]
    public async Task A_stored_value_the_rules_refuse_is_not_one_the_lock_keeps_out()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, Idle, "500"));
            await db.SaveChangesAsync();
        }

        Assert.Empty((await PreviewAsync(Idle, "15", true)).OwnValueStops);
        await SetAsync(Idle, "15", locked: true);
        Assert.Equal((RegionValueUse.Inherited, RegionValueUse.Inherited), await UsesAsync(Idle));
        Assert.Empty((await PreviewAsync(Idle, null, null)).OwnValueResumes);
    }

    [Fact]
    public async Task A_shortcuts_preview_says_where_its_keys_are_taken()
    {
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("Alt+J", null, null, null));

        Assert.Equal(["Alder Police"], (await PreviewAsync(Save, "Alt+J", false)).KeysAlreadyUsed);
        // Setting it all the same is the region's to decide: another agency's choice does not stop it.
        await SetAsync(Save, "Alt+J", locked: false);
        Assert.Equal("Alt+J", (await SendAsync(AgencyB, new GetMyHotkeysQuery())).Agency.Save);
    }

    [Fact]
    public async Task The_listing_shows_the_value_the_lock_and_who_uses_it_and_never_an_agencys_own_value()
    {
        await SetAsync(Save, "Alt+G", locked: false);
        await SendAsync(AgencyB, new UpdateAgencyHotkeysCommand(null, null, "Alt+Shift+J", null));

        var listing = await ListAsync();

        Assert.Equal(
            new[]
            {
                Links, Closes, ConfigurationKeys.HotkeyModify, ConfigurationKeys.HotkeyNew, ConfigurationKeys.HotkeyRelease, Save,
                ConfigurationKeys.SessionAbsoluteLimitHours, Idle,
            }.Order(StringComparer.Ordinal),
            listing.Select(s => s.Key).Order(StringComparer.Ordinal));
        var save = listing.Single(s => s.Key == Save);
        Assert.Equal(("Alt+S", "Alt+G", false, true, RegionLock.Fixed), (save.DefaultValue, save.Value, save.Locked, save.CanLock, save.LockMeans));
        Assert.Equal([("Alder Police", RegionValueUse.Inherited), ("Birch Police", RegionValueUse.Own)], save.Agencies.Select(a => (a.Name, a.Use)));
        Assert.False(listing.Single(s => s.Key == Links).CanLock);
        var idle = listing.Single(s => s.Key == Idle);
        Assert.Equal((RegionLock.Limit, (Stricter?)Stricter.Lower, (string?)null), (idle.LockMeans, idle.Stricter, idle.Value));
        Assert.DoesNotContain("Alt+Shift+J", JsonSerializer.Serialize(listing, AsWritten), StringComparison.Ordinal);
        Assert.Contains("Alt+G", JsonSerializer.Serialize(listing, AsWritten), StringComparison.Ordinal);
    }

    /// <summary>A shortcut from before they had rules is still what people press, so it is shown with why it would now be refused.</summary>
    [Fact]
    public async Task An_old_shortcut_the_rules_refuse_is_listed_with_why()
    {
        await StoreAsync(JurisdictionId, Save, "Ctrl+S");
        var save = (await ListAsync()).Single(s => s.Key == Save);
        Assert.Equal("Ctrl+S", save.Value);
        Assert.Contains("reserved by the browser", save.Problem, StringComparison.Ordinal);
        Assert.All(save.Agencies, a => Assert.False(a.RegionValueRefused)); // it is used all the same (PR 4a)
    }

    // ---- The stores ----

    /// <summary>D14: until PR 4b drops them, the old columns are written in the same save, so the previous image still sees the value.</summary>
    [Fact]
    public async Task The_old_columns_follow_the_rows_until_they_are_dropped()
    {
        await SetAsync(ConfigurationKeys.HotkeyNew, " alt + b ", locked: false);
        await SetAsync(Save, "Ctrl+Shift+S", locked: true);
        await SetAsync(Links, "On", locked: false);
        await SetAsync(Closes, "On", locked: false);

        Assert.Equal(
            [(Links, "On", false), (ConfigurationKeys.HotkeyNew, "Alt+B", false), (Save, "Ctrl+Shift+S", true), (Closes, "On", false)],
            await RowsAsync());
        var columns = await ColumnsAsync();
        Assert.Equal(("Alt+B", null, "Ctrl+Shift+S", null, true, true, false), (
            columns.HotkeyNew, columns.HotkeyModify, columns.HotkeySave, columns.HotkeyRelease,
            columns.AutoLinkNamesOnDefinitiveIdentifier, columns.MustCloseAllArrests, columns.MustCloseAllCitations));

        foreach (var key in new[] { ConfigurationKeys.HotkeyNew, Save, Links, Closes })
            await ResetAsync(key);
        columns = await ColumnsAsync();
        Assert.Equal((null, null, false, false), (columns.HotkeyNew, columns.HotkeySave, columns.AutoLinkNamesOnDefinitiveIdentifier, columns.MustCloseAllArrests));
    }

    /// <summary>Set again after a reset, a value goes back to the row it had: the unique index still holds it. Its lock does not come back.</summary>
    [Fact]
    public async Task A_value_set_again_uses_its_old_row_and_not_its_old_lock()
    {
        await SetAsync(Save, "Alt+G", locked: true);
        var id = Assert.Single(await RowIdsAsync());
        await ResetAsync(Save);
        await ResetAsync(Save); // already gone: nothing to do, and no second row in the log
        Assert.Equal(2, (await ChangesAsync()).Count);

        await SetAsync(Save, "Alt+J", locked: false);
        Assert.Equal([(Save, "Alt+J", false)], await RowsAsync());
        Assert.Equal([id], await RowIdsAsync());
    }

    [Fact]
    public async Task Saving_the_same_value_and_lock_again_records_nothing()
    {
        await SetAsync(Save, "Alt+G", locked: true);
        await SetAsync(Save, "alt+g", locked: true);
        var change = Assert.Single(await ChangesAsync());
        Assert.Equal("Information", change.Severity); // a shortcut is a preference, not a rule
        Assert.EndsWith("changed from the default to Alt+G, and locked.", change.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The writer looks past the jurisdiction filter (the start-up copy has no signed-in user), so it must name its own region:
    /// a save, whether it sets a value or takes one away, leaves another region's row of the same key alone.
    /// </summary>
    [Fact]
    public async Task A_save_leaves_another_regions_rows_alone()
    {
        await StoreAsync(_otherRegion, Save, "Alt+2");
        await StoreAsync(_otherRegion, Links, "On");

        foreach (var key in new[] { Save, Links })
            await ResetAsync(key);
        await SetAsync(Save, "Alt+G", locked: true);

        Assert.Equal([(Links, "On", false), (Save, "Alt+2", false)], await RowsAsync(_otherRegion));
        Assert.Equal([(Save, "Alt+G", true)], await RowsAsync());
    }

    /// <summary>
    /// Two administrators of one region save at the same moment: the first save of a value (both add the row), then a change
    /// of it (both hold the same version). The second is told so, and the first one's value stays.
    /// </summary>
    [Fact]
    public async Task The_second_of_two_saves_at_once_is_told_and_changes_nothing()
    {
        foreach (var (first, second) in new[] { ("Alt+G", "Alt+J"), ("Alt+K", "Alt+L") })
        {
            await using var one = CreateDb();
            await using var two = CreateDb();
            var rowsOne = await RegionSettingRows.LoadAsync(one, JurisdictionId, [Save], CancellationToken.None);
            var rowsTwo = await RegionSettingRows.LoadAsync(two, JurisdictionId, [Save], CancellationToken.None);
            rowsOne.Set(Save, first, locked: false, UserA);
            rowsTwo.Set(Save, second, locked: true, UserB);

            await rowsOne.SaveAsync(CancellationToken.None);
            var refused = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => rowsTwo.SaveAsync(CancellationToken.None));

            Assert.StartsWith("Someone else changed these settings", refused.Message, StringComparison.Ordinal);
            Assert.Equal([(Save, first, false)], await RowsAsync());
        }
    }

    /// <summary>Two first values, of two settings, share the region's one row of old columns until PR 4b drops them.</summary>
    [Fact]
    public async Task The_second_of_two_first_values_at_once_is_told_too()
    {
        await using var one = CreateDb();
        await using var two = CreateDb();
        var first = await FirstValueAsync(one, Save, "Alt+G");
        var second = await FirstValueAsync(two, ConfigurationKeys.HotkeyNew, "Alt+B");

        await first.SaveAsync(CancellationToken.None);
        var refused = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveAsync(CancellationToken.None));

        Assert.StartsWith("Someone else changed these settings", refused.Message, StringComparison.Ordinal);
        Assert.Equal([(Save, "Alt+G", false)], await RowsAsync());

        async Task<RegionSettingRows> FirstValueAsync(AppDbContext db, string key, string keys)
        {
            var rows = await RegionSettingRows.LoadAsync(db, JurisdictionId, [key], CancellationToken.None);
            rows.Set(key, keys, locked: false, UserA);
            await RegionSettingColumns.WriteAsync(db, JurisdictionId, key, keys, CancellationToken.None);
            return rows;
        }
    }

    /// <summary>A save that fails for another reason (here, a table that takes no row) is not called someone else's change.</summary>
    [Fact]
    public async Task A_save_that_fails_for_another_reason_keeps_its_own_error()
    {
        await using var db = CreateDb();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER TakesNoRow BEFORE INSERT ON JurisdictionSettings BEGIN SELECT RAISE(ABORT, 'no room'); END");
        var rows = await RegionSettingRows.LoadAsync(db, JurisdictionId, [Save], CancellationToken.None);
        rows.Set(Save, "Alt+G", locked: false, UserA);

        var failed = await Assert.ThrowsAsync<DbUpdateException>(() => rows.SaveAsync(CancellationToken.None));

        Assert.Contains("no room", failed.InnerException!.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// After a rollback the previous image changes the columns alone, and the copy does not run again. What is in use is the
    /// rows; the change is made again there, is recorded, and puts the two stores together.
    /// </summary>
    [Fact]
    public async Task A_change_made_on_the_previous_image_is_made_again_in_the_rows()
    {
        await using (var db = CreateDb())
        {
            var config = new JurisdictionConfiguration(JurisdictionId, false, false);
            config.SetNameAutoLinking(true);
            config.UpdateHotkeys(null, null, "Alt+G", null);
            db.JurisdictionConfigurations.Add(config);
            await db.SaveChangesAsync();
        }
        Assert.Equal((SettingSource.Default, "Off"), await InUseAsync(AgencyA, Links));

        // Left off: nothing changes for anyone, so nothing is recorded, and the column follows.
        await SetAsync(Links, "Off", locked: false);
        Assert.Empty(await ChangesAsync());
        Assert.False((await ColumnsAsync()).AutoLinkNamesOnDefinitiveIdentifier);

        await SetAsync(Links, "On", locked: false);
        await SetAsync(Save, "Alt+G", locked: false);
        Assert.Equal(2, (await ChangesAsync()).Count);
        Assert.Equal([(Links, "On", false), (Save, "Alt+G", false)], await RowsAsync());
    }

    // ---- The agency's own shortcuts ----

    /// <summary>
    /// D15 and D17: an agency's choice is its own row; keys the region already gives are no choice, so the agency follows the
    /// region again; and the product's keys over the region's are a choice, which the old page could not save.
    /// </summary>
    [Fact]
    public async Task An_agencys_shortcuts_are_its_own_where_they_differ_from_its_regions()
    {
        await SetAsync(Save, "Alt+G", locked: false);
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("alt+b", null, " Alt+G ", "Escape"));
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B")], await AgencyRowsAsync(AgencyA));

        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, null, "Alt+S", null));
        Assert.Equal([(Save, "Alt+S")], await AgencyRowsAsync(AgencyA));
        Assert.Equal(ClientHotkeysDto.Default, (await SendAsync(AgencyA, new GetMyHotkeysQuery())).Agency);
        Assert.Equal("Alt+G", (await SendAsync(AgencyB, new GetMyHotkeysQuery())).Agency.Save);

        var page = (await SendAsync(AgencyA, new GetAgencyHotkeysQuery())).Single(h => h.Action == HotkeyActions.Save);
        Assert.Equal(new AgencyHotkeyDto(HotkeyActions.Save, "Alt+S", "Alt+G", SettingSource.Agency, Locked: false), page);
    }

    /// <summary>The region coming round to an agency's keys does not make them the region's: only the agency takes its own away.</summary>
    [Fact]
    public async Task An_agencys_own_keys_stay_its_own_when_its_region_gives_the_same()
    {
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, null, "Alt+G", null));
        await SetAsync(Save, "Alt+G", locked: false);

        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("Alt+B", null, "Alt+G", null));
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B"), (Save, "Alt+G")], await AgencyRowsAsync(AgencyA));
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("Alt+B", null, null, null));
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B")], await AgencyRowsAsync(AgencyA));
        // One it does not have as its own is no choice of its own.
        await SendAsync(AgencyB, new UpdateAgencyHotkeysCommand(null, null, "Alt+G", null));
        Assert.Empty(await AgencyRowsAsync(AgencyB));
    }

    [Fact]
    public async Task A_locked_shortcut_is_refused_and_the_agencys_own_is_kept_for_later()
    {
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, null, "Alt+J", null));
        await SetAsync(Save, "Alt+G", locked: true);

        var page = (await SendAsync(AgencyA, new GetAgencyHotkeysQuery())).Single(h => h.Action == HotkeyActions.Save);
        Assert.Equal(new AgencyHotkeyDto(HotkeyActions.Save, "Alt+G", "Alt+G", SettingSource.Region, Locked: true, OwnKept: "Alt+J"), page);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, null, "Alt+K", null)));
        Assert.Equal("Save", Assert.Single(refused.Errors).PropertyName);

        // The page sends all four back: the locked one as it shows it, which touches nothing of the agency's own.
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("Alt+B", "F2", "Alt+G", "Escape"));
        Assert.Equal([(ConfigurationKeys.HotkeyNew, "Alt+B"), (Save, "Alt+J")], await AgencyRowsAsync(AgencyA));
        await ResetAsync(Save);
        Assert.Equal("Alt+J", (await SendAsync(AgencyA, new GetMyHotkeysQuery())).Agency.Save);
    }

    [Theory]
    [InlineData("Ctrl+S", "reserved by the browser")]
    [InlineData("banana", "is not a shortcut")]
    [InlineData("F2", "already used for Modify")]
    public async Task An_agencys_shortcut_keeps_to_the_rules(string keys, string why)
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, null, keys, null)));
        var error = Assert.Single(refused.Errors);
        Assert.Equal("Save", error.PropertyName);
        Assert.Contains(why, error.ErrorMessage, StringComparison.Ordinal);
        // The settings command is another way to the same value, with the same rules.
        await Assert.ThrowsAsync<ValidationException>(() => SetAgencyAsync(AgencyA, Save, keys));
        Assert.Empty(await AgencyRowsAsync(AgencyA));
    }

    [Fact]
    public async Task Two_shortcuts_may_change_places()
    {
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, "Alt+S", "F2", null));
        var inUse = (await SendAsync(AgencyA, new GetMyHotkeysQuery())).Agency;
        Assert.Equal(("Alt+S", "F2"), (inUse.Modify, inUse.Save));

        var refused = await Assert.ThrowsAsync<ValidationException>(() => SendAsync(AgencyA, new UpdateAgencyHotkeysCommand(null, "Alt+J", "Alt+J", null)));
        Assert.Equal(["Modify", "Save"], refused.Errors.Select(e => e.PropertyName));
    }

    /// <summary>A reset from the settings API gives a shortcut back its inherited keys, unless another action has taken them.</summary>
    [Fact]
    public async Task A_shortcut_is_not_reset_onto_keys_another_action_has()
    {
        await SendAsync(AgencyA, new UpdateAgencyHotkeysCommand("Alt+S", null, "Alt+J", null));

        var refused = await Assert.ThrowsAsync<ValidationException>(() => SendAsync(AgencyA, new ResetAgencySettingCommand(Save)));
        Assert.Contains("already used for New", refused.Message, StringComparison.Ordinal);
        await SendAsync(AgencyA, new ResetAgencySettingCommand(ConfigurationKeys.HotkeyNew));
        await SendAsync(AgencyA, new ResetAgencySettingCommand(Save));
        Assert.Empty(await AgencyRowsAsync(AgencyA));
    }

    /// <summary>
    /// A jurisdiction administrator may work in no agency. There is then no agency to set a value for, and one stored for none
    /// would be nobody's.
    /// </summary>
    [Fact]
    public async Task Nothing_is_set_for_no_agency()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(Guid.Empty, new UpdateAgencyHotkeysCommand("Alt+B", null, null, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(Guid.Empty, new SetAgencyConfigurationCommand(Closes, "On")));
        Assert.Empty(await AgencyRowsAsync(Guid.Empty));
        // The shortcuts page has nothing to offer there; the person still has shortcuts to press.
        Assert.Empty(await SendAsync(Guid.Empty, new GetAgencyHotkeysQuery()));
        Assert.Equal(ClientHotkeysDto.Default, (await SendAsync(Guid.Empty, new GetMyHotkeysQuery())).Agency);
    }

    // ---- Support ----

    private Task SetAsync(string key, string value, bool locked) => AsRegionAdminAsync(() => Send(new SetRegionSettingCommand(key, value, locked)));

    private Task ResetAsync(string key) => AsRegionAdminAsync(() => Send(new ResetRegionSettingCommand(key)));

    private async Task<RegionSettingEffectDto> PreviewAsync(string key, string? value, bool? locked)
    {
        RegionSettingEffectDto? effect = null;
        await AsRegionAdminAsync(async () => effect = await Send(new PreviewRegionSettingQuery(key, value, locked)));
        return effect!;
    }

    private async Task<IReadOnlyList<RegionSettingDto>> ListAsync()
    {
        IReadOnlyList<RegionSettingDto>? listing = null;
        await AsRegionAdminAsync(async () => listing = await Send(new GetRegionSettingsQuery()));
        return listing!;
    }

    private async Task<(RegionValueUse A, RegionValueUse B)> UsesAsync(string key)
    {
        var agencies = (await ListAsync()).Single(s => s.Key == key).Agencies;
        return (agencies.Single(a => a.AgencyId == AgencyA).Use, agencies.Single(a => a.AgencyId == AgencyB).Use);
    }

    private Task<T> SendAsync<T>(Guid agency, IRequest<T> request)
    {
        ActAs(agency == AgencyB ? UserB : UserA, agency);
        return Send(request);
    }

    private Task SendAsync(Guid agency, IRequest request)
    {
        ActAs(agency == AgencyB ? UserB : UserA, agency);
        return Send(request);
    }

    private Task SetAgencyAsync(Guid agency, string key, string value) => SendAsync(agency, new SetAgencyConfigurationCommand(key, value));

    private async Task<AgencySettingDto> SettingAsync(Guid agency, string key) =>
        (await SendAsync(agency, new GetAgencySettingsQuery())).Areas.SelectMany(a => a.Settings).Single(s => s.Key == key);

    private async Task<(SettingSource, string?)> InUseAsync(Guid agency, string key)
    {
        await using var db = CreateDb();
        var inUse = (await AgencySettings.ReadAsync(db, agency, CancellationToken.None)).InUse(SettingsCatalog.Get(key));
        return (inUse.Source, inUse.Value);
    }

    private async Task StoreAsync(Guid jurisdiction, string key, string value)
    {
        await using var db = CreateDb();
        db.JurisdictionSettings.Add(new JurisdictionSetting(jurisdiction, key, value));
        await db.SaveChangesAsync();
    }

    private Task<List<(string Key, string Value, bool Locked)>> RowsAsync() => RowsAsync(JurisdictionId);

    private async Task<List<(string Key, string Value, bool Locked)>> RowsAsync(Guid jurisdiction)
    {
        await using var db = CreateDb();
        return [.. (await RegionRows(db, jurisdiction).Where(s => !s.IsDeleted).ToListAsync())
            .Select(s => (s.Key, s.Value, s.Locked)).OrderBy(s => s.Key, StringComparer.Ordinal)];
    }

    private async Task<List<Guid>> RowIdsAsync()
    {
        await using var db = CreateDb();
        return await RegionRows(db, JurisdictionId).Select(s => s.Id).ToListAsync();
    }

    private static IQueryable<JurisdictionSetting> RegionRows(AppDbContext db, Guid jurisdiction) =>
        db.JurisdictionSettings.IgnoreQueryFilters().AsNoTracking().Where(s => s.JurisdictionId == jurisdiction);

    /// <summary>The agency's own rows, without the report approval the harness gives each of its agencies.</summary>
    private async Task<List<(string Key, string Value)>> AgencyRowsAsync(Guid agency)
    {
        await using var db = CreateDb();
        return [.. (await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking().Where(c => c.AgencyId == agency && !c.IsDeleted && c.Key != ConfigurationKeys.ReportApprovalRequired).ToListAsync())
            .Select(c => (c.Key, c.Value)).OrderBy(c => c.Key, StringComparer.Ordinal)];
    }

    private async Task<JurisdictionConfiguration> ColumnsAsync()
    {
        await using var db = CreateDb();
        return await db.JurisdictionConfigurations.AsNoTracking().SingleAsync(c => c.JurisdictionId == JurisdictionId);
    }

    private async Task<List<AuditLogReadModel>> ChangesAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == "RegionSettingChanged").OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
