using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 9a: a person's own shortcuts as settings of theirs, through the real pipeline and the real
/// <c>AppDbContext</c>. They are one for every agency the person works in (D25), a region's lock stops them and gives them back
/// (D7, D20), keys another action of an agency has are not used there, and a change that cannot work is refused where it is made.
/// </summary>
public sealed class OwnSettingsTests : MasterIndexHarness
{
    private const string New = ConfigurationKeys.HotkeyNew;
    private const string Modify = ConfigurationKeys.HotkeyModify;
    private const string Save = ConfigurationKeys.HotkeySave;
    private const string Release = ConfigurationKeys.HotkeyRelease;

    public OwnSettingsTests() => ActAs(UserA, AgencyA);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();

    // ---- Everywhere the person works ----

    [Fact]
    public async Task A_shortcut_of_the_persons_own_is_the_same_in_every_agency_and_in_none()
    {
        await SetAsync((Save, "ctrl+shift+s"));

        foreach (var agency in new[] { AgencyA, AgencyB, Guid.Empty })
        {
            ActAs(UserA, agency);
            Assert.Equal(("Ctrl+Shift+S", SettingSource.User), await InUseAsync(Save));
            Assert.Equal(ClientHotkeysDto.Default with { Save = "Ctrl+Shift+S" }, (await Send(new GetClientSettingsQuery())).Hotkeys);
        }
        // Nobody else has it.
        ActAs(UserB, AgencyA);
        Assert.Equal(("Alt+S", SettingSource.Default), await InUseAsync(Save));
        Assert.Equal([(UserA, Save, "Ctrl+Shift+S")], await RowsAsync());
    }

    /// <summary>D25: keys free in one agency can be another action's in the next; there the agency's stand, and the page can say which.</summary>
    [Fact]
    public async Task Keys_another_action_of_an_agency_has_are_not_used_there()
    {
        ActAs(UserB, AgencyB);
        await Send(new UpdateAgencyHotkeysCommand(null, "Alt+P", "Alt+G", null));
        ActAs(UserA, AgencyA);
        await SetAsync((Save, "Alt+P"));

        ActAs(UserA, AgencyB);
        Assert.Equal(new MySettingDto(Save, "Alt+G", SettingSource.Agency, null, "Alt+P", "Alt+G", SettingSource.Agency, KeysTakenBy: Modify), await SettingAsync(Save));
        Assert.Equal(ClientHotkeysDto.Default with { Modify = "Alt+P", Save = "Alt+G" }, (await Send(new GetClientSettingsQuery())).Hotkeys);

        // Something else saved there leaves it as it is, and so does sending it back as it is kept.
        await SetAsync((ConfigurationKeys.Theme, "dark"), (Save, "Alt+P"), (New, "Alt+B"));
        Assert.Equal([(New, "Alt+B"), (Save, "Alt+P")], await ShortcutsAsync());
        // Another choice of theirs that cannot be used there is refused there.
        Assert.Equal(["Alt+G is already used for Save. Choose another shortcut."], await RefusedAsync((Release, "Alt+G")));

        ActAs(UserA, AgencyA);
        Assert.Equal(("Alt+P", SettingSource.User), await InUseAsync(Save));
    }

    /// <summary>
    /// D25: keys an agency gives already, chosen by a person who works there, are their choice for the other agencies too, which
    /// give others. Sent back as they are kept, by a page that sends all four, they are no less theirs.
    /// </summary>
    [Fact]
    public async Task Keys_the_agency_gives_already_are_the_persons_choice_for_the_others()
    {
        ActAs(UserB, AgencyB);
        await Send(new UpdateAgencyHotkeysCommand(null, null, "Alt+P", null));
        ActAs(UserA, AgencyA);
        await SetAsync((Save, "Alt+Q"));

        ActAs(UserA, AgencyB);
        await SetAsync((Save, "Alt+P"));
        Assert.Equal(("Alt+P", SettingSource.User), await InUseAsync(Save));
        ActAs(UserA, AgencyA);
        Assert.Equal(("Alt+P", SettingSource.User), await InUseAsync(Save));

        ActAs(UserA, AgencyB);
        await Send(new SetMyHotkeysCommand("Alt+B", null, "Alt+P", null));
        Assert.Equal([(New, "Alt+B"), (Save, "Alt+P")], await ShortcutsAsync());
    }

    // ---- A region's lock ----

    /// <summary>
    /// What PR 5 left open: a region locks Save for all its officers, and those who had chosen their own press the region's
    /// from then on. Theirs is kept, may be taken away but not changed, and is back when the lock is lifted.
    /// </summary>
    [Fact]
    public async Task A_regions_lock_stops_a_persons_own_shortcut_and_gives_it_back()
    {
        await SetAsync((Save, "Alt+P"), (New, "Alt+B"));
        await LockAsync(Save, "Alt+G", locked: false);
        Assert.Equal(("Alt+P", SettingSource.User), await InUseAsync(Save));

        await LockAsync(Save, "Alt+G", locked: true);

        Assert.Equal(new MySettingDto(Save, "Alt+G", SettingSource.Region, SettingSource.Region, "Alt+P", "Alt+G", SettingSource.Region, null), await SettingAsync(Save));
        Assert.Equal(new ClientHotkeysDto("Alt+B", "F2", "Alt+G", "Escape"), (await Send(new GetClientSettingsQuery())).Hotkeys);
        // The older route shows the same: what is kept, and what is pressed.
        var older = await Send(new GetMyHotkeysQuery());
        Assert.Equal(("Alt+P", "Alt+G", "Alt+G"), (older.Overrides.Save, older.Effective.Save, older.Agency.Save));

        const string refusal = "Your region has set \"Shortcut: Save\" to Alt+G and locked it, so you can't choose your own.";
        Assert.Equal([refusal], await RefusedAsync((Save, "Alt+Q")));
        Assert.Equal([refusal], Messages(await Assert.ThrowsAsync<ValidationException>(() => Send(new SetMyHotkeysCommand("Alt+B", null, "Alt+Q", null)))));
        // The older route sends all four: the kept one, sent as it is kept, does not stop another's change.
        await Send(new SetMyHotkeysCommand("Alt+M", null, "Alt+P", null));
        Assert.Equal([(New, "Alt+M"), (Save, "Alt+P")], await ShortcutsAsync());
        // The keys the region locked for Save are Save's.
        Assert.Equal(["Alt+G is already used for Save. Choose another shortcut."], await RefusedAsync((New, "Alt+G")));

        await LockAsync(Save, "Alt+G", locked: false);
        Assert.Equal(("Alt+P", SettingSource.User), await InUseAsync(Save));

        await LockAsync(Save, "Alt+G", locked: true);
        await SetAsync((Save, null));
        Assert.Equal([(New, "Alt+M")], await ShortcutsAsync());
    }

    [Fact]
    public async Task A_lock_reaches_only_the_shortcut_it_is_on()
    {
        await LockAsync(Save, "Alt+G", locked: true);

        await SetAsync((New, "Alt+B"), (Modify, "Alt+M"), (Release, "Alt+Q"));

        Assert.Equal(new ClientHotkeysDto("Alt+B", "Alt+M", "Alt+G", "Alt+Q"), (await Send(new GetClientSettingsQuery())).Hotkeys);
        Assert.Null((await SettingAsync(New)).LockedBy);
    }

    // ---- Changes that cannot work ----

    [Fact]
    public async Task Two_actions_may_swap_keys_together_and_not_one_at_a_time()
    {
        Assert.Equal(["F2 is already used for Modify. Choose another shortcut."], await RefusedAsync((Save, "F2")));

        await SetAsync((Save, "F2"), (Modify, "Alt+S"));
        Assert.Equal(ClientHotkeysDto.Default with { Modify = "Alt+S", Save = "F2" }, (await Send(new GetClientSettingsQuery())).Hotkeys);

        // Taking one of the two away would give it keys the person chose for the other. Both go back together.
        Assert.Equal(["Save would go back to Alt+S, which you chose for Modify. Change Modify first."], await RefusedAsync((Save, null)));
        await SetAsync((Save, null), (Modify, null));
        Assert.Empty(await RowsAsync());
    }

    /// <summary>
    /// Where another of the person's own already keeps one from being used, taking it away changes nothing they press, so nothing
    /// is in the way.
    /// </summary>
    [Fact]
    public async Task A_shortcut_that_is_not_used_can_always_be_taken_away()
    {
        await SetAsync((Save, "F2"), (Modify, "Alt+S"));
        ActAs(UserB, AgencyA);
        await Send(new UpdateAgencyHotkeysCommand(null, null, "Alt+G", "Alt+S"));
        ActAs(UserA, AgencyA);
        // Release has Alt+S now, so Modify gives way, goes back to F2, and Save gives way to it.
        Assert.Equal((Release, Modify), ((await SettingAsync(Modify)).KeysTakenBy, (await SettingAsync(Save)).KeysTakenBy));

        await SetAsync((Save, null));

        Assert.Equal([(Modify, "Alt+S")], await ShortcutsAsync());
    }

    /// <summary>
    /// The agency gave two of its own actions the same keys years ago (there was no rule then). That is the agency's to part: the
    /// person may still change either of the others, and give one of the two keys of its own.
    /// </summary>
    [Fact]
    public async Task Two_actions_the_layers_above_left_with_the_same_keys_do_not_stop_a_person()
    {
        await using (var db = CreateDb())
        {
            db.JurisdictionSettings.AddRange(
                new Modules.Records.Domain.Entities.JurisdictionSetting(JurisdictionId, New, "Alt+G"),
                new Modules.Records.Domain.Entities.JurisdictionSetting(JurisdictionId, Save, "Alt+G"));
            await db.SaveChangesAsync();
        }

        await SetAsync((Modify, "Alt+M"));
        await SetAsync((Save, "Alt+P"));
        Assert.Equal(new ClientHotkeysDto("Alt+G", "Alt+M", "Alt+P", "Escape"), (await Send(new GetClientSettingsQuery())).Hotkeys);
        // Back to what the agency has, though New has it too: neither is the person's.
        await SetAsync((Save, null));
        Assert.Equal([(Modify, "Alt+M")], await ShortcutsAsync());
    }

    [Theory]
    [InlineData("Ctrl+T", "reserved by the browser")]
    [InlineData("Ctrl+K", "command palette")]
    [InlineData("Maria Garcia", "is not a shortcut")]
    public async Task Keys_that_cannot_be_a_shortcut_are_refused(string keys, string why)
    {
        Assert.Contains(why, Assert.Single(await RefusedAsync((ConfigurationKeys.Theme, "dark"), (Save, keys))), StringComparison.Ordinal);
        Assert.Empty(await RowsAsync());
    }

    // ---- What is recorded ----

    /// <summary>D28 and D36: one change row a save, with the old and new keys; what the person has already is no change.</summary>
    [Fact]
    public async Task A_change_is_one_audit_row_and_a_value_the_person_has_already_is_none()
    {
        await SetAsync((Save, null), (ConfigurationKeys.Theme, "system"));
        Assert.Empty(await RowsAsync());
        Assert.Empty(await ChangesAsync());

        await SetAsync((Save, "Alt+P"), (New, "Alt+B"));
        await SetAsync((Save, "alt+p"));

        var change = Assert.Single(await ChangesAsync());
        Assert.Equal((UserA, "UserPreference", "Own settings changed: Shortcut: Save, Shortcut: New."), (change.UserId, change.RecordType, change.Message));
        var save = JsonDocument.Parse(change.Payload).RootElement.GetProperty("Changed").GetProperty("Shortcut: Save");
        Assert.Equal((JsonValueKind.Null, "Alt+P"), (save.GetProperty("From").ValueKind, save.GetProperty("To").GetString()));
    }

    // ---- Support ----

    private Task<MySettingsDto> SetAsync(params (string Key, string? Value)[] changes) =>
        Send(new SetMySettingsCommand([.. changes.Select(c => new MySettingChange(c.Key, c.Value))]));

    private async Task<List<string>> RefusedAsync(params (string Key, string? Value)[] changes)
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetAsync(changes));
        // On the field of the change that cannot be made, which is the last one in each of these.
        Assert.All(refused.Errors, e => Assert.Equal($"Settings[{changes.Length - 1}].Value", e.PropertyName));
        return Messages(refused);
    }

    private static List<string> Messages(ValidationException refused) => [.. refused.Errors.Select(e => e.ErrorMessage)];

    private async Task<MySettingDto> SettingAsync(string key) => (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == key);

    private async Task<(string?, SettingSource)> InUseAsync(string key)
    {
        var setting = await SettingAsync(key);
        return (setting.Value, setting.Source);
    }

    /// <summary>The region's administrator sets a shortcut; the person acting is the same afterwards.</summary>
    private Task LockAsync(string key, string value, bool locked) => AsRegionAdminAsync(() => Send(new SetRegionSettingCommand(key, value, locked)));

    private async Task<List<(Guid UserId, string Key, string Value)>> RowsAsync()
    {
        await using var db = CreateDb();
        return [.. (await db.UserSettings.IgnoreQueryFilters().AsNoTracking().ToListAsync())
            .Select(s => (s.UserId, s.Key, s.Value)).OrderBy(s => s.Key, StringComparer.Ordinal)];
    }

    /// <summary>The shortcuts kept for the person, in use or not.</summary>
    private async Task<List<(string Key, string Value)>> ShortcutsAsync() =>
        [.. (await RowsAsync()).Where(r => r.UserId == UserA && r.Key != ConfigurationKeys.Theme).Select(r => (r.Key, r.Value))];

    private async Task<List<AuditLogReadModel>> ChangesAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType == "UserSettingsChanged").ToListAsync();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
