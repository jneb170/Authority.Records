using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Configurations.ByRole;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.CreateAgencyRole;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 10, the role layer, through the real pipeline and the real <c>AppDbContext</c>: the people of a role get what
/// their agency gave it (D20), somebody with several roles gets the highest-ranked one's alone (D21), a lock stops every layer
/// below it (D11, D22), and none of it changes what anybody may do (D24).
/// </summary>
public sealed class RoleSettingsTests : MasterIndexHarness
{
    private const string Screen = ConfigurationKeys.StartingScreen;
    private const string Home = StartingScreens.Home;
    private const string FirstList = StartingScreens.FirstList;
    private const string Search = StartingScreens.Search;
    private const string Reserve = "custom-abcdef123456";
    private const string Cadet = "custom-zyxwvu654321";

    public RoleSettingsTests() => ActAs(UserA, AgencyA);

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
        services.AddSingleton<IUserRoleStore, NoAccountsRoleStore>();
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
    }

    // ---- What the people of a role get ----

    [Fact]
    public async Task The_people_of_a_role_get_what_their_agency_gave_it_and_nobody_else_does()
    {
        await GiveAsync(RoleNames.Records, Search);

        Assert.Equal((Search, SettingSource.Role), await HasAsync(RoleNames.Records));
        Assert.Equal((Home, SettingSource.Default), await HasAsync(RoleNames.Officer));
        // The same role in another agency is another role.
        ActAs(UserA, AgencyB);
        Assert.Equal((Home, SettingSource.Default), await HasAsync(RoleNames.Records));
        // Somebody working in no agency has no role there.
        ActAs(UserA, Guid.Empty);
        Assert.Equal((Home, SettingSource.Default), await HasAsync(RoleNames.Records));
    }

    [Fact]
    public async Task A_person_chooses_over_their_roles_value_until_it_is_locked_and_has_theirs_back_after()
    {
        await GiveAsync(RoleNames.Records, Search);
        await ChooseAsync(RoleNames.Records, FirstList);
        Assert.Equal(new MySettingDto(Screen, FirstList, SettingSource.User, null, FirstList, Search, SettingSource.Role, null), await MineAsync(RoleNames.Records));

        await GiveAsync(RoleNames.Records, Search, locked: true);
        Assert.Equal(new MySettingDto(Screen, Search, SettingSource.Role, SettingSource.Role, FirstList, Search, SettingSource.Role, null), await MineAsync(RoleNames.Records));
        Assert.Equal(["Your agency has set \"Starting screen\" to Search and locked it, so you can't choose your own."],
            Messages(await Assert.ThrowsAsync<ValidationException>(() => ChooseAsync(RoleNames.Records, Home))));

        // Another role of theirs, ranked higher and with no value, is the one that speaks: no lock then.
        Assert.Equal((FirstList, SettingSource.User), await HasAsync(RoleNames.Supervisor, RoleNames.Records));

        await TakeAwayAsync(RoleNames.Records);
        Assert.Equal(new MySettingDto(Screen, FirstList, SettingSource.User, null, FirstList, Home, SettingSource.Default, null), await MineAsync(RoleNames.Records));
        // Given again it is no lock: that went with the value.
        await GiveAsync(RoleNames.Records, Search);
        Assert.Equal((FirstList, SettingSource.User), await HasAsync(RoleNames.Records));
        Assert.Equal([(RoleNames.Records, Search, false)], await RowsAsync());
    }

    /// <summary>D21: with several roles the highest-ranked one's settings apply; one with none of its own leaves the agency's, not a lower role's.</summary>
    [Fact]
    public async Task Somebody_with_several_roles_gets_the_highest_ranked_ones_alone()
    {
        await GiveAsync(RoleNames.Officer, FirstList);
        await GiveAsync(RoleNames.Records, Search);
        string[] both = [RoleNames.Records, RoleNames.Officer];

        // The standard order has the officer before the records clerk.
        Assert.Equal((FirstList, SettingSource.Role), await HasAsync(both));
        await OrderAsync(RoleNames.Records);
        Assert.Equal((Search, SettingSource.Role), await HasAsync(both));
        // Roles left out come after those named, so the supervisor's is not reached, and once named it is, value or none.
        Assert.Equal((Search, SettingSource.Role), await HasAsync([RoleNames.Supervisor, .. both]));
        await OrderAsync(RoleNames.Supervisor, RoleNames.Records);
        Assert.Equal((Home, SettingSource.Default), await HasAsync([RoleNames.Supervisor, .. both]));

        await AdminAsync(new ResetRoleOrderCommand());
        await AdminAsync(new ResetRoleOrderCommand());
        Assert.Equal((FirstList, SettingSource.Role), await HasAsync(both));
    }

    [Fact]
    public async Task A_custom_role_has_settings_too_and_once_retired_they_are_kept_and_used_by_nobody()
    {
        await CustomAsync(Reserve, "Reserve officer");
        await GiveAsync(Reserve, Search, locked: true);
        await GiveAsync(RoleNames.Officer, FirstList);
        await OrderAsync(Reserve, RoleNames.Officer);
        Assert.Equal((Search, SettingSource.Role), await HasAsync(Reserve, RoleNames.Officer));

        // The order never stops a role being retired, and the next role of theirs speaks.
        await RetireAsync(Reserve, retired: true);
        Assert.Equal((FirstList, SettingSource.Role), await HasAsync(Reserve, RoleNames.Officer));
        Assert.Contains((Reserve, Search, true), await RowsAsync());
        await Assert.ThrowsAsync<RoleRetiredException>(() => GiveAsync(Reserve, Home));
        await Assert.ThrowsAsync<RoleRetiredException>(() => TakeAwayAsync(Reserve));
        var seen = await RoleSettingsAsync();
        Assert.Equal((Reserve, "Reserve officer", true), (seen.Order[0].Role, seen.Order[0].Name, seen.Order[0].IsRetired));

        await RetireAsync(Reserve, retired: false);
        Assert.Equal((Search, SettingSource.Role), await HasAsync(Reserve, RoleNames.Officer));
    }

    /// <summary>D22: a copy starts with what the role it was made from may do, never with how it looks.</summary>
    [Fact]
    public async Task A_role_made_from_another_has_none_of_its_settings()
    {
        await GiveAsync(RoleNames.Officer, Search, locked: true);

        // An administrator who is an officer too: a role is copied whole only by who holds all of it, and Admin holds no lookups (1G.1, D6).
        ActInRoles(RolePermissions.For(RoleNames.Admin).Union(RolePermissions.For(RoleNames.Officer)).ToHashSet(), RoleNames.Admin, RoleNames.Officer);
        var made = await Send(new CreateAgencyRoleCommand("Night shift", null, RoleNames.Officer, null, ConfirmRestrictedAccess: true));

        Assert.Equal((Home, SettingSource.Default), await HasAsync(made.Role));
        Assert.Equal([(RoleNames.Officer, Search, true)], await RowsAsync());
    }

    /// <summary>D20: a screen the person can't open is passed over for them, and its lock with it; nothing is stored or taken away.</summary>
    [Fact]
    public async Task A_screen_the_person_cannot_open_is_passed_over_for_them()
    {
        await AgencyAsync(Screen, FirstList);
        await GiveAsync(RoleNames.Records, Search, locked: true);

        var evidenceOnly = new HashSet<string> { Permissions.EvidenceRead };
        ActInRoles(evidenceOnly, RoleNames.Records);
        Assert.Equal(new MySettingDto(Screen, FirstList, SettingSource.Agency, null, null, FirstList, SettingSource.Agency, null),
            (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == Screen));
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetMySettingsCommand([new MySettingChange(Screen, Search)])));
        Assert.Equal(["You can't open Search, so you can't choose it for \"Starting screen\"."], Messages(refused));

        Assert.Equal((Search, SettingSource.Role), await HasAsync(RoleNames.Records));
        Assert.Equal([(RoleNames.Records, Search, true)], await RowsAsync());
    }

    // ---- The agency's own lock ----

    [Fact]
    public async Task The_agencys_lock_stops_its_roles_values_and_the_peoples_own_and_refuses_new_ones()
    {
        await GiveAsync(RoleNames.Records, Search);
        await ChooseAsync(RoleNames.Records, Home);

        await AgencyAsync(Screen, FirstList, locked: true);
        Assert.Equal(new MySettingDto(Screen, FirstList, SettingSource.Agency, SettingSource.Agency, Home, FirstList, SettingSource.Agency, null), await MineAsync(RoleNames.Records));
        Assert.Equal(["Your agency has set \"Starting screen\" to First list they can read and locked it, so a role can't have its own."],
            Messages(await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, Home))));
        Assert.Equal(SettingSource.Agency, (await RoleSettingsAsync()).Settings.Single(s => s.Key == Screen).Roles.Single(r => r.Role == RoleNames.Officer).LockedAbove);
        // What a role has can still be taken away under it.
        await GiveAndTakeUnderLockAsync();

        // A change that does not mention the lock leaves it; a reset takes it away with the value.
        await AgencyAsync(Screen, Search);
        Assert.Equal((Search, SettingSource.Agency), await HasAsync(RoleNames.Records));
        await AdminAsync(new ResetAgencySettingCommand(Screen));
        Assert.Equal((Home, SettingSource.User), await HasAsync(RoleNames.Records));

        async Task GiveAndTakeUnderLockAsync()
        {
            await TakeAwayAsync(RoleNames.Records);
            Assert.Empty(await RowsAsync());
        }
    }

    /// <summary>D11 for the shortcuts, which no role holds: the agency's lock stops the people's own, and unlocked theirs are back.</summary>
    [Fact]
    public async Task An_agency_locks_a_shortcut_for_everyone_who_works_there()
    {
        const string save = ConfigurationKeys.HotkeySave;
        ActInRole(RoleNames.Officer);
        await Send(new SetMySettingsCommand([new MySettingChange(save, "Alt+P")]));

        await AdminAsync(new UpdateAgencyHotkeysCommand(null, null, null, null, new AgencyHotkeyLocks(Save: true)));
        ActInRole(RoleNames.Officer);
        Assert.Equal("Alt+S", (await Send(new GetClientSettingsQuery())).Hotkeys.Save);
        Assert.Equal(SettingSource.Agency, (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == save).LockedBy);
        // Where they work for another agency nothing is locked.
        ActAs(UserA, AgencyB);
        Assert.Equal("Alt+P", (await Send(new GetClientSettingsQuery())).Hotkeys.Save);

        ActAs(UserA, AgencyA);
        await AdminAsync(new UpdateAgencyHotkeysCommand(null, null, "Alt+S", null, new AgencyHotkeyLocks(Save: false)));
        ActInRole(RoleNames.Officer);
        Assert.Equal("Alt+P", (await Send(new GetClientSettingsQuery())).Hotkeys.Save);
    }

    /// <summary>
    /// A lock stays until somebody lifts it: recording the keys the agency would have anyway keeps them its own, and locked. Going
    /// back to what it inherits takes the lock away.
    /// </summary>
    [Fact]
    public async Task A_locked_shortcut_changed_to_the_inherited_keys_stays_locked()
    {
        await ShortcutsAsync(new(null, null, "Alt+J", null, new AgencyHotkeyLocks(Save: true)));

        await ShortcutsAsync(new(null, null, "alt+s", null));
        Assert.Equal((SettingSource.Agency, "Alt+S", true), await SaveKeysAsync());

        await ShortcutsAsync(new(null, null, null, null));
        Assert.Equal((SettingSource.Default, "Alt+S", false), await SaveKeysAsync());
        // Unlocked, the keys it would have anyway are no choice of its own, as before.
        await ShortcutsAsync(new(null, null, "Alt+J", null));
        await ShortcutsAsync(new(null, null, "Alt+S", null));
        Assert.Equal((SettingSource.Default, "Alt+S", false), await SaveKeysAsync());
    }

    /// <summary>The region may give one action keys the agency chose for another. That is not a lock's to part, so one can still be placed or lifted.</summary>
    [Fact]
    public async Task A_lock_alone_does_not_judge_keys_that_are_in_use_already()
    {
        await ShortcutsAsync(new(null, "Alt+J", null, null));
        await AsRegionAdminAsync(() => Send(new SetRegionSettingCommand(ConfigurationKeys.HotkeySave, "Alt+J", Locked: false)));

        await ShortcutsAsync(new(null, "Alt+J", null, null, new AgencyHotkeyLocks(Modify: true, Save: true)));
        Assert.Equal((SettingSource.Agency, "Alt+J", true), await SaveKeysAsync());
        await ShortcutsAsync(new(null, "Alt+J", "Alt+J", null, new AgencyHotkeyLocks(Modify: false)));
        // Another action's new keys are judged against them, as ever.
        await Assert.ThrowsAsync<ValidationException>(() => ShortcutsAsync(new("Alt+J", "Alt+J", "Alt+J", null)));

        // The same through the one route every setting has.
        await AgencyAsync(ConfigurationKeys.HotkeySave, "Alt+J", locked: false);
        Assert.Equal((SettingSource.Agency, "Alt+J", false), await SaveKeysAsync());
        await Assert.ThrowsAsync<ValidationException>(() => AgencyAsync(ConfigurationKeys.HotkeyNew, "Alt+J", locked: true));
    }

    /// <summary>A lock on keys the agency only inherits makes them its own while it lasts: lifted, a change its region makes reaches it again.</summary>
    [Fact]
    public async Task Lifting_a_lock_from_the_inherited_keys_leaves_the_agency_following_its_region()
    {
        await ShortcutsAsync(new(null, null, null, null, new AgencyHotkeyLocks(Save: true)));
        Assert.Equal((SettingSource.Agency, "Alt+S", true), await SaveKeysAsync());

        // As the page sends it: the keys the agency has now, and the lock lifted.
        await ShortcutsAsync(new(null, null, "Alt+S", null, new AgencyHotkeyLocks(Save: false)));
        Assert.Equal((SettingSource.Default, "Alt+S", false), await SaveKeysAsync());
        await AsRegionAdminAsync(() => Send(new SetRegionSettingCommand(ConfigurationKeys.HotkeySave, "Alt+V", Locked: false)));
        Assert.Equal((SettingSource.Region, "Alt+V", false), await SaveKeysAsync());

        // Keys of the agency's own stay its own, also once unlocked.
        await ShortcutsAsync(new(null, null, "Alt+J", null, new AgencyHotkeyLocks(Save: true)));
        await ShortcutsAsync(new(null, null, "Alt+J", null, new AgencyHotkeyLocks(Save: false)));
        Assert.Equal((SettingSource.Agency, "Alt+J", false), await SaveKeysAsync());
    }

    /// <summary>The page sends the lock with no keys when they went back and the box was ticked again: the inherited keys are the agency's own then, locked.</summary>
    [Fact]
    public async Task A_lock_asked_for_with_no_keys_locks_the_inherited_ones()
    {
        await ShortcutsAsync(new(null, null, "Alt+J", null, new AgencyHotkeyLocks(Save: true)));

        await ShortcutsAsync(new(null, null, null, null, new AgencyHotkeyLocks(Save: true)));

        Assert.Equal((SettingSource.Agency, "Alt+S", true), await SaveKeysAsync());
    }

    private Task ShortcutsAsync(UpdateAgencyHotkeysCommand command) => AdminAsync(command);

    private async Task<(SettingSource, string, bool)> SaveKeysAsync()
    {
        ActInRole(RoleNames.Admin);
        var save = (await Send(new GetAgencyHotkeysQuery())).Single(h => h.Action == HotkeyActions.Save);
        return (save.Source, save.InUse, save.LockedForPeople);
    }

    /// <summary>A rule has nobody below the agency, so there is nothing to lock, and saying so beats storing a lock that does nothing.</summary>
    [Fact]
    public async Task A_setting_nobody_below_the_agency_may_hold_cannot_be_locked_or_given_to_a_role()
    {
        await Assert.ThrowsAsync<ValidationException>(() => AgencyAsync(ConfigurationKeys.ReleaseResponseDays, "5", locked: true));
        await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, "5", key: ConfigurationKeys.ReleaseResponseDays));
        await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, "Alt+Q", key: ConfigurationKeys.HotkeySave));
        await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, "dark", key: ConfigurationKeys.Theme));
        await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, "Dashboard"));
        await Assert.ThrowsAnyAsync<Exception>(() => GiveAsync("NoSuchRole", Search));
        await Assert.ThrowsAnyAsync<Exception>(() => GiveAsync(RoleNames.Super, Search));
        Assert.Empty(await RowsAsync());
    }

    // ---- Who may, and what it changes ----

    /// <summary>D21 and D24: the order names the agency's own roles alone, changed by whoever manages roles and by nobody else.</summary>
    [Fact]
    public async Task The_order_is_changed_with_the_roles_permission_and_names_this_agencys_roles_alone()
    {
        await CustomAsync(Cadet, "Cadet");
        ActAs(UserA, AgencyB);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => OrderAsync(Cadet, RoleNames.Admin));
        Assert.Contains($"{Cadet} is not a role of this agency.", Messages(refused));
        foreach (var wrong in new string[][] { [], [RoleNames.Super], ["Night shift"], [RoleNames.Admin, RoleNames.Admin], [null!, RoleNames.Admin] })
            await Assert.ThrowsAsync<ValidationException>(() => OrderAsync(wrong));

        ActInRoles(RolePermissions.For(RoleNames.Admin).Except([Permissions.AdminRoles]).ToHashSet(), RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRoleOrderCommand([RoleNames.Admin])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRoleSettingCommand(RoleNames.Admin, Screen, Search, false)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetRoleSettingsQuery()));
        // Nor through the agency's settings, which ask for the settings permission alone.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RoleOrder, RoleNames.Admin)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ResetAgencySettingCommand(ConfigurationKeys.RoleOrder)));
        Assert.Empty(await RowsAsync());
    }

    /// <summary>
    /// A page sends every role, and the column holds 500 characters on PostgreSQL (any number on SQLite, so the length is judged
    /// here): the roles at the end that rank there unnamed are left out, and an order that can't be kept that way is refused.
    /// </summary>
    [Fact]
    public async Task An_order_too_long_to_keep_whole_leaves_out_the_roles_that_rank_there_unnamed()
    {
        var own = Enumerable.Range(0, 25).Select(i => $"custom-{i:d12}").ToList();
        foreach (var key in own)
            await CustomAsync(key, "Post " + key[^2..]);

        string[] wanted = [own[3], RoleNames.Command, own[0], .. RoleNames.Agency.Where(r => r != RoleNames.Command), .. own.Where(k => k != own[3] && k != own[0])];
        await OrderAsync(wanted);
        Assert.Equal(wanted, (await RoleSettingsAsync()).Order.Select(r => r.Role));
        await using (var db = CreateDb())
            Assert.InRange((await db.AgencyConfigurations.SingleAsync(c => c.Key == ConfigurationKeys.RoleOrder)).Value.Length, 1, ConfigurationKeys.MaxValueLength);

        var tooMany = await Assert.ThrowsAsync<ValidationException>(() => OrderAsync([.. RoleNames.Agency, .. own.AsEnumerable().Reverse()]));
        Assert.Contains("more roles than an order can name", Assert.Single(Messages(tooMany)), StringComparison.Ordinal);
        Assert.Equal(wanted, (await RoleSettingsAsync()).Order.Select(r => r.Role));
    }

    /// <summary>D24: every role's order, value and lock leave every role's permissions, and who counts as holding one, as they were.</summary>
    [Fact]
    public async Task No_value_at_any_layer_changes_what_a_role_may_do()
    {
        await CustomAsync(Reserve, "Reserve officer");
        var roles = Provider.GetRequiredService<IAgencyRolePermissions>();
        Dictionary<string, List<string>> Held() => roles.ActiveRoles(AgencyA)
            .ToDictionary(r => r, r => roles.GrantsFor(AgencyA, r).Select(g => $"{g.Key}@{g.Value}").Order(StringComparer.Ordinal).ToList());
        var before = Held();
        Assert.Contains(Reserve, before.Keys);

        await OrderAsync([Reserve, .. RoleNames.Agency.Reverse()]);
        foreach (var role in before.Keys)
            await GiveAsync(role, Search, locked: true);
        await AgencyAsync(Screen, Search, locked: true);
        roles.Invalidate(AgencyA);

        Assert.Equal(before, Held());
    }

    // ---- The screen that sets them ----

    /// <summary>D20: a lock on a screen a role can't open stops nothing for its people, so the role may still be given another.</summary>
    [Fact]
    public async Task An_agencys_lock_on_a_screen_a_role_cannot_open_does_not_stop_that_role()
    {
        await CustomAsync(Reserve, "Evidence helper", Permissions.EvidenceRead);
        await AgencyAsync(Screen, Search, locked: true);

        await GiveAsync(Reserve, FirstList);

        ActInRoles(new HashSet<string> { Permissions.EvidenceRead }, Reserve);
        var theirs = (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == Screen);
        Assert.Equal((FirstList, SettingSource.Role, null), (theirs.Value, theirs.Source, theirs.LockedBy));
        var roles = Assert.Single((await RoleSettingsAsync()).Settings, s => s.Key == Screen).Roles;
        Assert.Equal(new RoleSettingDto(Reserve, FirstList, false, FirstList, SettingSource.Role, null, true), roles.Single(r => r.Role == Reserve));
        Assert.Equal(new RoleSettingDto(RoleNames.Officer, null, false, Search, SettingSource.Agency, SettingSource.Agency, true), roles.Single(r => r.Role == RoleNames.Officer));
        await Assert.ThrowsAsync<ValidationException>(() => GiveAsync(RoleNames.Officer, FirstList));
    }

    /// <summary>D21: with no order chosen the agency's own roles rank as they were made, whatever their keys sort as.</summary>
    [Fact]
    public async Task Custom_roles_nobody_ranked_rank_as_they_were_made()
    {
        await CustomAsync(Cadet, "Cadet");
        await CustomAsync(Reserve, "Reserve officer");
        await GiveAsync(Reserve, Search);
        await GiveAsync(Cadet, FirstList);

        Assert.Equal([.. RoleNames.Agency, Cadet, Reserve], (await RoleSettingsAsync()).Order.Select(r => r.Role));
        Assert.Equal((FirstList, SettingSource.Role), await HasAsync(Reserve, Cadet));
    }

    /// <summary>D21: a page that saves the order as it is shown must not demote a role that is only away.</summary>
    [Fact]
    public async Task A_retired_role_nobody_ranked_is_shown_where_it_ranks_once_reinstated()
    {
        await CustomAsync(Cadet, "Cadet");
        await CustomAsync(Reserve, "Reserve officer");
        await RetireAsync(Cadet, retired: true);
        string[] standard = [.. RoleNames.Agency, Cadet, Reserve];

        var shown = (await RoleSettingsAsync()).Order;
        Assert.Equal(standard, shown.Select(r => r.Role));
        Assert.Equal([Cadet], shown.Where(r => r.IsRetired).Select(r => r.Role));
        // Saved as it is shown, the retired role with it.
        await OrderAsync([.. shown.Select(r => r.Role)]);

        await RetireAsync(Cadet, retired: false);
        Assert.Equal(standard, (await RoleSettingsAsync()).Order.Select(r => r.Role));
    }

    /// <summary>The Cases list asks for incidents too, so reading cases alone opens no list, and the value is passed over.</summary>
    [Fact]
    public async Task Reading_cases_alone_opens_no_record_list()
    {
        await CustomAsync(Reserve, "Case reader", Permissions.CaseRead);
        await GiveAsync(Reserve, FirstList);

        var role = Assert.Single((await RoleSettingsAsync()).Settings, s => s.Key == Screen).Roles.Single(r => r.Role == Reserve);
        Assert.Equal((FirstList, Home, false), (role.OwnValue, role.Value, role.CanOpen));
    }

    [Fact]
    public async Task What_each_role_has_is_listed_in_the_order_of_the_roles()
    {
        await CustomAsync(Reserve, "Reserve officer");
        var standard = await RoleSettingsAsync();
        Assert.False(standard.OrderIsOwn);
        Assert.Equal([.. RoleNames.Agency, Reserve], standard.Order.Select(r => r.Role));

        await AgencyAsync(Screen, FirstList);
        await GiveAsync(RoleNames.Records, Search, locked: true);
        await GiveAsync(RoleNames.Auditor, Search);
        await OrderAsync(RoleNames.Records, Reserve);

        var seen = await RoleSettingsAsync();
        Assert.True(seen.OrderIsOwn);
        Assert.Equal([RoleNames.Records, Reserve, .. RoleNames.Agency.Where(r => r != RoleNames.Records)], seen.Order.Select(r => r.Role));
        var setting = Assert.Single(seen.Settings, s => s.Key == Screen);
        // The home page's settings are a role's to have too (Documents/specs/web-home.md, "The page by the person's job").
        Assert.Equal(
            [
                ConfigurationKeys.HomeCaseQueues, ConfigurationKeys.HomeNewButtons, ConfigurationKeys.HomeNumbers,
                ConfigurationKeys.HomeRecordsWork, ConfigurationKeys.HomeReviewWork, Screen,
            ],
            seen.Settings.Select(s => s.Key).Order(StringComparer.Ordinal));
        Assert.Equal((Screen, FirstList, SettingSource.Agency, true), (setting.Key, setting.AgencyValue, setting.AgencySource, setting.MayLock));
        Assert.Equal((FirstList, false), (setting.AgencyOwnValue, setting.AgencyLocked));
        Assert.Equal((null, false), (standard.Settings.Single(s => s.Key == Screen).AgencyOwnValue, standard.Settings.Single(s => s.Key == Screen).AgencyLocked));
        Assert.Equal(seen.Order.Select(r => r.Role), setting.Roles.Select(r => r.Role));
        Assert.Equal(new RoleSettingDto(RoleNames.Records, Search, true, Search, SettingSource.Role, null, true), setting.Roles[0]);
        Assert.Equal(new RoleSettingDto(RoleNames.Officer, null, false, FirstList, SettingSource.Agency, null, true), setting.Roles.Single(r => r.Role == RoleNames.Officer));
        await AgencyAsync(Screen, Home, locked: true);
        var lockedForAll = Assert.Single((await RoleSettingsAsync()).Settings, s => s.Key == Screen);
        Assert.Equal((Home, true), (lockedForAll.AgencyOwnValue, lockedForAll.AgencyLocked));
        Assert.Equal(new RoleSettingDto(RoleNames.Records, Search, true, Home, SettingSource.Agency, SettingSource.Agency, true), lockedForAll.Roles[0]);
        // An auditor can't open the search, so theirs is passed over for anyone who is only that, and they have the agency's.
        Assert.Equal(new RoleSettingDto(RoleNames.Auditor, Search, false, FirstList, SettingSource.Agency, null, false), setting.Roles.Single(r => r.Role == RoleNames.Auditor));
    }

    // ---- The audit trail (D28) ----

    [Fact]
    public async Task Every_change_of_a_roles_setting_is_one_line_of_the_agencys_trail()
    {
        await CustomAsync(Reserve, "Reserve officer");
        await GiveAsync(RoleNames.Officer, Search);
        await GiveAsync(RoleNames.Officer, Search);
        await GiveAsync(RoleNames.Officer, Search, locked: true);
        await GiveAsync(RoleNames.Officer, Home, locked: true);
        await GiveAsync(RoleNames.Officer, Search, locked: false);
        await TakeAwayAsync(RoleNames.Officer);
        await TakeAwayAsync(RoleNames.Officer);
        await GiveAsync(Reserve, Search, locked: true);

        var written = await ChangesAsync<AgencyRoleSettingChangedDomainEvent>();
        Assert.Equal(
            [
                "Role Officer: Starting screen changed from the agency's to \"Search\".",
                "Role Officer: Starting screen locked at \"Search\".",
                "Role Officer: Starting screen changed from \"Search\" to \"Home\", still locked.",
                "Role Officer: Starting screen changed from \"Home\" to \"Search\", and unlocked.",
                "Role Officer: Starting screen changed from \"Search\" to the agency's.",
            ],
            written.Take(5).Select(w => w.Message));
        Assert.All(written, w => Assert.Equal(("Role", "SettingChanged", AgencyA), (w.RecordType, w.ActionType, w.AgencyId)));
        Assert.EndsWith("Starting screen changed from the agency's to \"Search\", and locked.", written[5].Message, StringComparison.Ordinal);
        Assert.Equal(6, written.Count);
    }

    /// <summary>
    /// D28: a line says the order as it is now, whole, also with as many roles as it may name; the payload holds the one before. The
    /// same order again is no change.
    /// </summary>
    [Fact]
    public async Task A_change_of_the_order_is_said_in_full_once()
    {
        await CustomAsync(Cadet, "Cadet");
        string[] order = [RoleNames.Records, Cadet, .. RoleNames.Agency.Where(r => r != RoleNames.Records)];

        await OrderAsync([.. RoleNames.Agency, Cadet]);
        await OrderAsync(order);
        await OrderAsync(order);
        await AdminAsync(new ResetRoleOrderCommand());

        // The harness stores settings of its own.
        var said = (await ChangesAsync<AgencyConfigurationSetDomainEvent>()).Where(a => a.Payload.Contains($"\"{ConfigurationKeys.RoleOrder}\"", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, said.Count);
        Assert.Equal($"The order of the roles was changed. Highest first: {string.Join(", ", order.Select(RoleNames.DisplayName))}.", said[1].Message);
        Assert.Contains($"{RoleNames.Agency[^1]},{Cadet}", said[1].Payload, StringComparison.Ordinal);
        Assert.StartsWith($"The order of the roles went back to the standard one. It was, highest first: {RoleNames.DisplayName(RoleNames.Records)}, {Cadet}, ",
            Assert.Single(await ChangesAsync<AgencyConfigurationDeletedDomainEvent>()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agencys_lock_is_said_in_its_audit_line()
    {
        await AgencyAsync(Screen, Search);
        await AgencyAsync(Screen, Search, locked: true);
        await AgencyAsync(Screen, FirstList);
        await AgencyAsync(Screen, Search, locked: false);

        Assert.Equal(
            [
                "Configuration StartingScreen set to \"Search\".",
                "Configuration StartingScreen locked against roles' and people's own at \"Search\".",
                "Configuration StartingScreen changed from \"Search\" to \"FirstList\".",
                "Configuration StartingScreen unlocked, and changed from \"FirstList\" to \"Search\".",
            ],
            (await ChangesAsync<AgencyConfigurationSetDomainEvent>()).Where(w => w.Message.Contains(Screen, StringComparison.Ordinal)).Select(w => w.Message));
    }

    // ---- Helpers ----

    private async Task AdminAsync(MediatR.IRequest request)
    {
        ActInRole(RoleNames.Admin);
        await Send(request);
    }

    /// <summary>The agency's own value; with no <paramref name="locked"/> said, its lock is left as it is.</summary>
    private async Task AgencyAsync(string key, string value, bool? locked = null)
    {
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(key, value, locked));
    }

    private Task GiveAsync(string role, string value, bool locked = false, string key = Screen) => AdminAsync(new SetRoleSettingCommand(role, key, value, locked));

    private Task TakeAwayAsync(string role) => AdminAsync(new ResetRoleSettingCommand(role, Screen));

    private Task OrderAsync(params string[] roles) => AdminAsync(new SetRoleOrderCommand(roles));

    private async Task<RoleSettingsDto> RoleSettingsAsync()
    {
        ActInRole(RoleNames.Admin);
        return await Send(new GetRoleSettingsQuery());
    }

    private async Task ChooseAsync(string role, string value)
    {
        ActInRole(role);
        await Send(new SetMySettingsCommand([new MySettingChange(Screen, value)]));
    }

    /// <summary>The starting screen of somebody who holds these roles, who can open every screen, and where it comes from.</summary>
    private async Task<(string?, SettingSource)> HasAsync(params string[] roles)
    {
        ActInRoles(RolePermissions.For(RoleNames.Admin), roles);
        var setting = (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == Screen);
        return (setting.Value, setting.Source);
    }

    private async Task<MySettingDto> MineAsync(string role)
    {
        ActInRole(role);
        return (await Send(new GetMySettingsQuery())).Settings.Single(s => s.Key == Screen);
    }

    private static List<string> Messages(ValidationException refused) => [.. refused.Errors.Select(e => e.ErrorMessage)];

    private async Task<List<(string Role, string Value, bool Locked)>> RowsAsync()
    {
        await using var db = CreateDb();
        return [.. (await db.AgencyRoleSettings.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync()).Select(s => (s.RoleName, s.Value, s.Locked))];
    }

    private async Task CustomAsync(string key, string name, params string[] permissions)
    {
        await using var db = CreateDb();
        db.AgencyRoles.Add(AgencyRole.CreateCustom(JurisdictionId, AgencyA, key, name, null, RoleNames.Officer,
            permissions is [] ? [Permissions.RecordsRead, Permissions.IncidentRead] : permissions, RoleGrants.StoredDefaults(RoleNames.Officer)));
        await db.SaveChangesAsync();
        Provider.GetRequiredService<IAgencyRolePermissions>().Invalidate(AgencyA);
    }

    private async Task RetireAsync(string key, bool retired)
    {
        await using var db = CreateDb();
        var version = (await db.AgencyRoles.AsNoTracking().SingleAsync(r => r.RoleName == key)).Version;
        ActInRole(RoleNames.Admin);
        await (retired ? Send(new RetireAgencyRoleCommand(key, version)) : Send(new ReinstateAgencyRoleCommand(key, version, ConfirmRestrictedAccess: true)));
    }

    /// <summary>The audit rows of the changes of one kind, oldest first.</summary>
    private async Task<List<AuditLogReadModel>> ChangesAsync<TEvent>()
    {
        var type = AuditEventTypeFormatter.FromType(typeof(TEvent));
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == type).OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
