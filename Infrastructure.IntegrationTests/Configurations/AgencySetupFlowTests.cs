using FluentValidation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Agency setup from the defaults (roadmap 1.26) against the real <c>AppDbContext</c> on SQLite, run as a jurisdiction
/// admin (no agency of their own): what setup writes, that applying the defaults again changes nothing, and that the
/// audit rows belong to the new agency's trail.
/// </summary>
public sealed class AgencySetupFlowTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Tenant _tenant = new();
    private readonly Directory _directory = new();
    private readonly Accounts _accounts;
    private readonly DefaultRoles _roles = new();
    private readonly CallerRoles _mine = new();

    public AgencySetupFlowTests()
    {
        _accounts = new Accounts(_directory);
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task Setup_stores_the_state_the_zone_and_the_changed_choices_only_and_creates_the_agency()
    {
        var result = await SetUpAsync(new SetUpAgencyCommand(" Main Police ", "mpd", "tx", "Central Standard Time",
            TimeDisplayFormats.Hour12, IncidentFormat: ConfigurationKeys.DefaultIncidentFormat));

        Assert.Equal("MPD", result.Code);
        var created = Assert.Single(_directory.Created);
        Assert.Equal((result.AgencyId, JurisdictionId, "Main Police", "MPD", UserId.ToString()), created);

        await using var read = CreateContext();
        var settings = await read.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == result.AgencyId)
            .ToDictionaryAsync(c => c.Key, c => c.Value);
        Assert.Equal(new Dictionary<string, string>
        {
            [ConfigurationKeys.AgencyState] = "TX",
            [ConfigurationKeys.TimeZoneId] = "America/Chicago",
            [ConfigurationKeys.TimeDisplayFormat] = TimeDisplayFormats.Hour12,
        }, settings);
        Assert.Equal(settings.Keys.Order(), result.Defaults.SettingsWritten.Order());
        // No administrator asked for: none is made, and nothing says that one was not.
        Assert.Equal((null, null), (result.Administrator, result.AdministratorNotCreated));
        Assert.Empty(_accounts.Calls);
        Assert.Empty(_accounts.TurnsTaken);

        var types = await read.PicklistItems.Where(p => p.AgencyId == result.AgencyId).Select(p => p.PicklistType).Distinct().ToListAsync();
        Assert.Contains(PicklistTypes.ArrestType, types);
        Assert.DoesNotContain(types, OfficialPicklists.Contains);
        Assert.Equal(types.Order(), result.Defaults.PicklistsSeeded.Order());
        // The lists that follow the state's law are the agency's state's, as they are where a list is first read.
        foreach (var type in PicklistDefaults.StateDependent)
            Assert.Equal(
                PicklistDefaults.For(type, StateProfile.FromConfigValue("TX")).Select(d => d.Value).Order(),
                (await read.PicklistItems.Where(p => p.AgencyId == result.AgencyId && p.PicklistType == type).Select(p => p.Value).ToListAsync()).Order());
        Assert.Empty(await read.AgencyRoles.IgnoreQueryFilters().Where(r => r.AgencyId == result.AgencyId).ToListAsync());

        // The evidence picklists and the starter storage locations (roadmap 1.11, D10).
        Assert.Contains(PicklistTypes.EvidenceCategory, types);
        var locations = await read.EvidenceStorageLocations.IgnoreQueryFilters().Where(l => l.AgencyId == result.AgencyId).ToListAsync();
        Assert.Equal(Modules.Records.Application.Evidence.Locations.EvidenceDefaults.StarterTree.Select(l => l.Code).Order(),
            locations.Select(l => l.Code).Order());
        Assert.Equal(locations.Count, result.Defaults.EvidenceLocationsSeeded);
        Assert.All(locations, l => Assert.Equal(JurisdictionId, l.JurisdictionId));
    }

    [Fact]
    public async Task Setup_says_what_the_new_agency_has_from_its_region_and_stores_none_of_it()
    {
        // Roadmap 3.11 PR 7 (D17). Another region's value is not among them.
        await using (var db = CreateContext())
        {
            db.JurisdictionSettings.AddRange(
                new JurisdictionSetting(JurisdictionId, ConfigurationKeys.SessionAbsoluteLimitHours, "10"),
                new JurisdictionSetting(JurisdictionId, ConfigurationKeys.SessionIdleLockMinutes, "20", locked: true),
                new JurisdictionSetting(JurisdictionId, ConfigurationKeys.MustCloseAllArrests, "Off", locked: true),
                new JurisdictionSetting(JurisdictionId, ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"),
                new JurisdictionSetting(Guid.NewGuid(), ConfigurationKeys.HotkeyNew, "Alt+J"));
            await db.SaveChangesAsync();
        }

        AgencySetupDefaults defaults;
        await using (var db = CreateContext())
            defaults = await new GetAgencySetupDefaultsHandler(db, _tenant, _directory, _mine).Handle(new GetAgencySetupDefaultsQuery(), CancellationToken.None);
        Assert.Equal(
            [
                (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, RegionLock.None, true),
                (ConfigurationKeys.MustCloseAllArrests, RegionLock.Fixed, false),
                (ConfigurationKeys.SessionAbsoluteLimitHours, RegionLock.None, false),
                (ConfigurationKeys.SessionIdleLockMinutes, RegionLock.Limit, false),
            ],
            defaults.FromRegion.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => (r.Key, r.Lock, r.RegionOnly)));
        // A choice is named by its label.
        var off = SettingsCatalog.Get(ConfigurationKeys.MustCloseAllArrests).AllowedValues.Single(c => c.Code == "Off").Label;
        Assert.Equal(off, defaults.FromRegion.Single(r => r.Key == ConfigurationKeys.MustCloseAllArrests).Value);

        var result = await SetUpAsync(new SetUpAgencyCommand("Lake Police", "LPD", "TX", "America/Chicago"));
        await using var read = CreateContext();
        var settings = await AgencySettings.ReadAsync(read, result.AgencyId, CancellationToken.None);
        Assert.Equal([ConfigurationKeys.AgencyState, ConfigurationKeys.TimeZoneId], settings.StoredRows.Select(r => r.Key).Order());
        Assert.Equal(["10", "20"], [settings.Effective(ConfigurationKeys.SessionAbsoluteLimitHours)!, settings.Effective(ConfigurationKeys.SessionIdleLockMinutes)!]);
    }

    [Fact]
    public async Task Every_audit_row_of_setup_is_filed_under_the_new_agency()
    {
        var result = await SetUpAsync(new SetUpAgencyCommand("North", "N", "TX", "America/Chicago"));

        await using var read = CreateContext();
        var rows = await read.AuditLogReadModels.ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(result.AgencyId, r.AgencyId));
        var setUp = Assert.Single(rows, r => r.Message.StartsWith("Agency North (N) set up from the defaults; the person who set it up was made a member", StringComparison.Ordinal));
        Assert.Contains("state TX, time zone America/Chicago", setUp.Message);
        Assert.Contains(rows, r => r.Message.Contains("Configuration TimeZoneId set to \"America/Chicago\""));
    }

    [Fact]
    public async Task Setup_renames_and_retires_default_roles_and_creates_units_in_the_new_agencys_trail()
    {
        // Roadmap 1.3R PR 9 (R22).
        var result = await SetUpAsync(new SetUpAgencyCommand("South", "S", "TX", "America/Chicago",
            Roles:
            [
                new(RoleNames.Officer, " Deputy "), new(RoleNames.Dispatcher, Retire: true), new(RoleNames.Analyst, "Statistics", Retire: true),
                // Neither renamed nor retired: no row, so it follows the code.
                new(RoleNames.Records), new(RoleNames.Supervisor, RoleNames.DisplayName(RoleNames.Supervisor)),
            ],
            Units: [new(" Patrol ", " PAT "), new("Night Patrol", " ")]));

        Assert.Equal([RoleNames.Officer, RoleNames.Analyst], result.Structure.RolesRenamed);
        Assert.Equal([RoleNames.Dispatcher, RoleNames.Analyst], result.Structure.RolesRetired);
        Assert.Equal(2, result.Structure.UnitsCreated);

        await using var read = CreateContext();
        var roles = await read.AgencyRoles.IgnoreQueryFilters().OrderBy(r => r.RoleName).ToListAsync();
        Assert.Equal(
            [(RoleNames.Analyst, "Statistics", true), (RoleNames.Dispatcher, null, true), (RoleNames.Officer, "Deputy", false)],
            roles.Select(r => (r.RoleName, r.DisplayName, r.IsRetired)));
        // Nothing is granted or taken from a role's permissions: each follows its default (D37).
        Assert.All(roles, r =>
        {
            Assert.Equal((JurisdictionId, result.AgencyId, AgencyRoleKind.Default), (r.JurisdictionId, r.AgencyId, r.Kind));
            Assert.Null(r.Permissions);
            Assert.Null(r.Basis);
        });
        var units = await read.OrgUnits.IgnoreQueryFilters().OrderBy(u => u.Name).ToListAsync();
        Assert.Equal([("Night Patrol", null), ("Patrol", "PAT")], units.Select(u => (u.Name, u.Code)));
        Assert.All(units, u => Assert.Equal(
            (JurisdictionId, result.AgencyId, null, true, Modules.Records.Domain.Common.RecordRestrictions.None),
            (u.JurisdictionId, u.AgencyId, u.ParentId, u.IsActive, u.DefaultRestriction)));
        Assert.Empty(await read.Personnel.IgnoreQueryFilters().ToListAsync());

        // Each has a row of its own in the new agency's trail, and the setup's row says what was done.
        var rows = await read.AuditLogReadModels.ToListAsync();
        Assert.All(rows, row => Assert.Equal((result.AgencyId, UserId), (row.AgencyId, row.UserId)));
        Assert.Contains(rows, row => row.Message.Contains("Deputy", StringComparison.Ordinal) && row.Message.Contains(RoleNames.Officer, StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Message.Contains("Night Patrol", StringComparison.Ordinal));
        Assert.Contains("2 unit(s) created. Roles retired: Dispatcher, Analyst. Roles renamed: Officer, Analyst.",
            Assert.Single(rows, row => row.Message.StartsWith("Agency South (S) set up from the defaults", StringComparison.Ordinal)).Message);
        // What the checks read of the agency before it had any of this is forgotten.
        Assert.Contains(result.AgencyId, _roles.Invalidated);
        Assert.Contains(result.AgencyId, Today.Invalidated);

        // Applying the defaults to it touches neither.
        _directory.Agencies[result.AgencyId] = new AgencyListing(result.AgencyId, JurisdictionId, "South", "S", true);
        Assert.Empty((await ApplyAsync(new ApplyAgencyDefaultsCommand(result.AgencyId)))!.SettingsWritten);
        await using var after = CreateContext();
        Assert.Equal(roles.Select(r => r.Version), await after.AgencyRoles.IgnoreQueryFilters().OrderBy(r => r.RoleName).Select(r => r.Version).ToListAsync());
        Assert.Equal(2, await after.OrgUnits.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_role_a_setting_names_is_not_retired_by_setup_and_nothing_is_written()
    {
        // R5, by the values the new agency starts with.
        SetUpAgencyCommand Retiring(params string[] roles) =>
            new("Dale", "D", "TX", "America/Chicago", Roles: [.. roles.Select(role => new SetupRole(role, Retire: true))], Units: [new("Patrol")]);

        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetUpAsync(Retiring(RoleNames.Dispatcher, RoleNames.Supervisor, RoleNames.Command)));
        Assert.Equal(["Roles[1].Retire", "Roles[2].Retire"], refused.Errors.Select(e => e.PropertyName));
        Assert.Contains($"\"{SettingsCatalog.Get(ConfigurationKeys.LockTakeoverRoles).Title}\"", refused.Errors.First().ErrorMessage);
        Assert.Empty(_directory.Created);
        await using (var read = CreateContext())
        {
            Assert.Empty(await read.AgencyRoles.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await read.OrgUnits.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await read.AgencyConfigurations.IgnoreQueryFilters().ToListAsync());
        }

        // What the wizard is told beforehand is the same.
        await using (var db = CreateContext())
        {
            var defaults = await new GetAgencySetupDefaultsHandler(db, _tenant, _directory, _mine).Handle(new GetAgencySetupDefaultsQuery(), CancellationToken.None);
            Assert.Equal(RoleNames.Agency, defaults.Roles.Select(r => r.Role));
            Assert.Equal([RoleNames.Admin, RoleNames.Command, RoleNames.Supervisor], defaults.Roles.Where(r => r.NotRetired is not null).Select(r => r.Role));
            Assert.Equal(refused.Errors.First().ErrorMessage, defaults.Roles.Single(r => r.Role == RoleNames.Supervisor).NotRetired);
            Assert.All(defaults.Roles, r => Assert.NotEmpty(r.Description));
            Assert.Contains(defaults.UnitsStillToAdd, defaults.StillToAdd);
            Assert.Equal(6, defaults.DefaultUnits.Count);
        }

        await SetUpAsync(Retiring(RoleNames.Dispatcher));
        Assert.Single(_directory.Created);
    }

    [Fact]
    public async Task Applying_the_defaults_again_or_after_a_change_writes_nothing()
    {
        var result = await SetUpAsync(new SetUpAgencyCommand("East", "E", "TX", "America/Chicago", TimeDisplayFormats.Hour12));
        _directory.Agencies[result.AgencyId] = new AgencyListing(result.AgencyId, JurisdictionId, "East", "E", true);

        // The agency changes its zone and resets its clock to the default, then the defaults are applied again.
        await using (var db = CreateContext())
        {
            var rows = await db.AgencyConfigurations.Where(c => c.AgencyId == result.AgencyId).ToListAsync();
            rows.Single(c => c.Key == ConfigurationKeys.TimeZoneId).Update("America/Denver");
            rows.Single(c => c.Key == ConfigurationKeys.TimeDisplayFormat).SoftDelete(UserId);
            var item = await db.PicklistItems.FirstAsync(p => p.AgencyId == result.AgencyId && p.PicklistType == PicklistTypes.ArrestType);
            item.Deactivate();
            await db.SaveChangesAsync();
        }
        var before = await CountsAsync(result.AgencyId);

        var again = await ApplyAsync(new ApplyAgencyDefaultsCommand(result.AgencyId));

        Assert.NotNull(again);
        Assert.Empty(again.SettingsWritten);
        Assert.Empty(again.PicklistsSeeded);
        Assert.Equal(0, again.EvidenceLocationsSeeded);
        Assert.Equal(before, await CountsAsync(result.AgencyId));
        await using var read = CreateContext();
        var stored = await read.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.AgencyId == result.AgencyId).ToListAsync();
        Assert.Equal("America/Denver", stored.Single(c => c.Key == ConfigurationKeys.TimeZoneId).Value);
        Assert.Equal("TX", stored.Single(c => c.Key == ConfigurationKeys.AgencyState).Value);
        Assert.True(stored.Single(c => c.Key == ConfigurationKeys.TimeDisplayFormat).IsDeleted);
    }

    [Fact]
    public async Task Applying_the_defaults_fills_in_an_agency_created_before_setup()
    {
        var agencyId = Guid.NewGuid();
        _directory.Agencies[agencyId] = new AgencyListing(agencyId, JurisdictionId, "Old", "OLD", true);

        var applied = await ApplyAsync(new ApplyAgencyDefaultsCommand(agencyId));

        // Only what the agency already runs on: the default state and zone, which an unset one means.
        Assert.NotNull(applied);
        Assert.Equal([ConfigurationKeys.AgencyState, ConfigurationKeys.TimeZoneId], applied.SettingsWritten);
        Assert.NotEmpty(applied.PicklistsSeeded);
        // An existing agency's storage locations are its custodians' to add (SeedEvidenceDefaultsCommand, evidence.manage).
        Assert.Equal(0, applied.EvidenceLocationsSeeded);
        await using var read = CreateContext();
        Assert.Empty(await read.EvidenceStorageLocations.IgnoreQueryFilters().Where(l => l.AgencyId == agencyId).ToListAsync());
        var stored = await read.AgencyConfigurations.Where(c => c.AgencyId == agencyId).ToDictionaryAsync(c => c.Key, c => c.Value);
        Assert.Equal(ConfigurationKeys.DefaultAgencyState, stored[ConfigurationKeys.AgencyState]);
        Assert.Equal(ConfigurationKeys.DefaultTimeZoneId, stored[ConfigurationKeys.TimeZoneId]);
        Assert.Contains(await read.AuditLogReadModels.Where(r => r.AgencyId == agencyId).Select(r => r.Message).ToListAsync(),
            m => m.StartsWith("Missing defaults applied to Old (OLD): state TX", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agency_with_its_state_stored_keeps_it_and_its_trail_still_records_what_was_applied()
    {
        var agencyId = Guid.NewGuid();
        _directory.Agencies[agencyId] = new AgencyListing(agencyId, JurisdictionId, "Stored", "ST", true);
        await using (var db = CreateContext())
        {
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, agencyId, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }

        var applied = await ApplyAsync(new ApplyAgencyDefaultsCommand(agencyId));

        Assert.NotNull(applied);
        Assert.Equal([ConfigurationKeys.TimeZoneId], applied.SettingsWritten);
        await using var read = CreateContext();
        Assert.Equal("OK", (await read.AgencyConfigurations.SingleAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyState)).Value);
        Assert.Contains(await read.AuditLogReadModels.Where(r => r.AgencyId == agencyId).Select(r => r.Message).ToListAsync(),
            m => m.StartsWith("Missing defaults applied to Stored (ST): state OK", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agency_of_another_jurisdiction_or_none_is_not_found()
    {
        var other = Guid.NewGuid();
        _directory.Agencies[other] = new AgencyListing(other, Guid.NewGuid(), "Elsewhere", "X", true);

        Assert.Null(await ApplyAsync(new ApplyAgencyDefaultsCommand(other)));
        Assert.Null(await ApplyAsync(new ApplyAgencyDefaultsCommand(Guid.NewGuid())));
        await using var read = CreateContext();
        Assert.Empty(await read.AgencyConfigurations.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_code_in_use_or_a_bad_value_writes_nothing()
    {
        _directory.CodeInUse = true;
        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            SetUpAsync(new SetUpAgencyCommand("Dup", "MPD", "TX", "Mars/Olympus")));

        Assert.Contains(refused.Errors, e => e.PropertyName == nameof(SetUpAgencyCommand.Code));
        Assert.Contains(refused.Errors, e => e.PropertyName == ConfigurationKeys.TimeZoneId && e.ErrorMessage.StartsWith("Time zone", StringComparison.Ordinal));
        Assert.Empty(_directory.Created);
        await using var read = CreateContext();
        Assert.Empty(await read.AgencyConfigurations.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await read.PicklistItems.ToListAsync());
    }

    [Fact]
    public async Task An_administrator_is_made_in_the_agency_once_it_is_there()
    {
        // Roadmap 1.5 PR 9.
        var result = await SetUpAsync(WithAdministrator);

        Assert.Equal(["Check", "Create"], _accounts.Calls);
        Assert.Equal(result.AgencyId, _accounts.Made!.PrimaryAgencyId);
        Assert.Equal((Accounts.NewId, Accounts.TemporaryPassword), (result.Administrator!.Id, result.Administrator.TemporaryPassword));
        Assert.Null(result.AdministratorNotCreated);
        Assert.Equal([RoleNames.Admin], _accounts.RolesGiven);
        // The turn is held from before the check until the roles are given (Accounts asserts it at each), and given back.
        Assert.Equal([result.AgencyId], Assert.Single(_accounts.TurnsTaken));
        Assert.Equal(0, _accounts.TurnsHeld);
        // The setup's own rows, in the agency's trail, never hold the password.
        await using var read = CreateContext();
        Assert.DoesNotContain(await read.AuditLogReadModels.ToListAsync(),
            row => (row.Message + row.Payload).Contains(Accounts.TemporaryPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_administrator_who_is_refused_leaves_no_agency_and_none_of_its_defaults()
    {
        _directory.CodeInUse = true;
        _accounts.Refuses = [new UserAccountRefusal("DuplicateUserName", "Taken.")];
        // A setup refused anyway does not say whether the address has an account.
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetUpAsync(WithAdministrator));
        Assert.Equal(nameof(SetUpAgencyCommand.Code), Assert.Single(refused.Errors).PropertyName);
        Assert.Empty(_accounts.Calls);

        _directory.CodeInUse = false;
        refused = await Assert.ThrowsAsync<ValidationException>(() => SetUpAsync(WithAdministrator));
        Assert.Equal("Administrator.Email", Assert.Single(refused.Errors).PropertyName);

        // D37: a role that grants what the caller's own does not, in the agency about to be made.
        _accounts.Refuses = [];
        _roles.AdminLacks = Permissions.CaseSupervise;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetUpAsync(WithAdministrator with
        {
            Administrator = WithAdministrator.Administrator! with { Roles = [RoleNames.Admin, RoleNames.InvestigationsSupervisor] },
        }));

        Assert.Empty(_directory.Created);
        Assert.DoesNotContain("Create", _accounts.Calls);
        await using var read = CreateContext();
        Assert.Empty(await read.AgencyConfigurations.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await read.PicklistItems.ToListAsync());
    }

    [Fact]
    public async Task An_account_that_fails_after_the_agency_is_made_leaves_the_agency_working_and_says_so()
    {
        _accounts.CreateFails = true;

        var result = await SetUpAsync(WithAdministrator);

        Assert.Equal(result.AgencyId, Assert.Single(_directory.Created).Item1);
        Assert.Null(result.Administrator);
        Assert.Equal(FirstAdministratorAccount.NotCreated, result.AdministratorNotCreated);
        Assert.Contains(ConfigurationKeys.AgencyState, result.Defaults.SettingsWritten);
        var row = Assert.Single(_accounts.Rows);
        Assert.Equal((AuditOutcomes.Failed, result.AgencyId), (row.Outcome, row.AgencyId!.Value));
    }

    [Fact]
    public async Task A_role_the_person_setting_up_holds_is_left_out_only_when_Admin_could_bring_it_back()
    {
        // They become a member, so they hold it in the new agency, and reinstating a held role is a grant (R5, D37): the agency's
        // administrators must hold all it grants. Records, evidence and the custodian's roles grant what Admin does not; an analyst's grants nothing more.
        _mine.Standing = [RoleNames.Admin, RoleNames.Analyst, RoleNames.Records, RoleNames.EvidenceTechnician];
        SetUpAgencyCommand Retiring(params string[] roles) =>
            new("Elm", "E", "TX", "America/Chicago", Roles: [.. roles.Select(role => new SetupRole(role, Retire: true))]);

        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            SetUpAsync(Retiring(RoleNames.Analyst, RoleNames.Records, RoleNames.RecordsSupervisor, RoleNames.EvidenceTechnician)));
        Assert.Equal(["Roles[1].Retire", "Roles[3].Retire"], refused.Errors.Select(e => e.PropertyName));
        Assert.All(refused.Errors, e => Assert.StartsWith("You hold the ", e.ErrorMessage, StringComparison.Ordinal));
        Assert.Empty(_directory.Created);

        await using (var db = CreateContext())
        {
            var defaults = await new GetAgencySetupDefaultsHandler(db, _tenant, _directory, _mine).Handle(new GetAgencySetupDefaultsQuery(), CancellationToken.None);
            Assert.Equal(
                [RoleNames.Admin, RoleNames.Command, RoleNames.EvidenceTechnician, RoleNames.Records, RoleNames.Supervisor],
                defaults.Roles.Where(r => r.NotRetired is not null).Select(r => r.Role).Order(StringComparer.Ordinal));
        }

        // Held, but Admin holds all of it; and one they do not hold, whatever it grants.
        var result = await SetUpAsync(Retiring(RoleNames.Analyst, RoleNames.RecordsSupervisor));
        Assert.Equal([RoleNames.Analyst, RoleNames.RecordsSupervisor], result.Structure.RolesRetired);
    }

    [Fact]
    public async Task The_setup_row_keeps_the_unit_count_when_the_role_lists_run_past_its_length()
    {
        var named = RoleNames.Agency.Where(r => r != RoleNames.Admin).ToList();
        var result = await SetUpAsync(new SetUpAgencyCommand(new string('N', SetUpAgencyCommand.MaxNameLength), "LONG", "TX", "America/Chicago",
            Roles:
            [
                .. named.Select((role, i) => new SetupRole(role, $"Renamed {i}",
                    Retire: role is not (RoleNames.Supervisor or RoleNames.Command))),
            ],
            Units: [new("Patrol")]));

        await using var read = CreateContext();
        var row = Assert.Single(await read.AuditLogReadModels.ToListAsync(),
            r => r.Message.StartsWith("Agency N", StringComparison.Ordinal) && r.Message.Contains("set up from the defaults", StringComparison.Ordinal));
        Assert.Contains("1 unit(s) created. Roles retired: ", row.Message);
    }

    private static readonly SetUpAgencyCommand WithAdministrator = new("West Police", "WPD", "TX", "America/Chicago",
        Administrator: new FirstAdministrator("Dana", "Rivera", "dana.rivera@agency.example"));

    private async Task<(int Settings, int Items, int Active)> CountsAsync(Guid agencyId)
    {
        await using var read = CreateContext();
        return (
            await read.AgencyConfigurations.IgnoreQueryFilters().CountAsync(c => c.AgencyId == agencyId),
            await read.PicklistItems.CountAsync(p => p.AgencyId == agencyId),
            await read.PicklistItems.CountAsync(p => p.AgencyId == agencyId && p.IsActive));
    }

    private async Task<AgencySetUpResult> SetUpAsync(SetUpAgencyCommand command)
    {
        await using var db = CreateContext();
        var today = new Today();
        var assignment = new UserRoleAssignment(_accounts, _accounts, _roles, today, _tenant, _accounts, SystemAuditOrigin.Instance,
            new SeparationOfDuties(db, _roles, _accounts, today), NullLogger<UserRoleAssignment>.Instance);
        var firstAdministrator = new FirstAdministratorAccount(_accounts, new UserAccountOpening(_accounts, _accounts, assignment), assignment,
            new LastAdministratorRule(_accounts, _roles, today, _directory, _accounts), _tenant, _accounts, new NoAuditIdentifierTokenizer(),
            NullLogger<FirstAdministratorAccount>.Instance);
        return await new SetUpAgencyHandler(db, _tenant, _directory, _roles, today, _mine, firstAdministrator).Handle(command, CancellationToken.None);
    }

    private async Task<AgencyDefaultsResult?> ApplyAsync(ApplyAgencyDefaultsCommand command)
    {
        await using var db = CreateContext();
        return await new ApplyAgencyDefaultsHandler(db, _tenant, _directory).Handle(command, CancellationToken.None);
    }

    private SqliteTestAppDbContext CreateContext() => new(_options, _tenant, new TestDomainEventDispatcher());

    public void Dispose() => _connection.Dispose();

    /// <summary>A jurisdiction admin: no agency of their own.</summary>
    private sealed class Tenant : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetUserId() => UserId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class Directory : IAgencyDirectory
    {
        public bool CodeInUse { get; set; }
        public Dictionary<Guid, AgencyListing> Agencies { get; } = [];
        public List<(Guid, Guid, string, string, string?)> Created { get; } = [];

        public Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Agencies.GetValueOrDefault(agencyId));

        public Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyListing>>([.. Agencies.Values.Where(a => a.JurisdictionId == jurisdictionId && a.IsActive)]);

        public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("TX");

        public Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default) =>
            Task.FromResult(CodeInUse);

        public Task CreateAsync(Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default)
        {
            Created.Add((agencyId, jurisdictionId, name, code, memberUserId));
            return Task.CompletedTask;
        }
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        /// <summary>A permission the Admin role does not hold, in any agency.</summary>
        public string? AdminLacks { get; set; }

        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            role == RoleNames.Admin ? RolePermissions.For(role).Where(p => p != AdminLacks).ToHashSet() : RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public List<Guid> Invalidated { get; } = [];
        public void Invalidate(Guid agencyId) => Invalidated.Add(agencyId);
    }

    /// <summary>
    /// The accounts store and its ports, as setup's first administrator meets them (roadmap 1.5 PR 9): the caller, an Admin of no home
    /// agency who belongs to the agencies <paramref name="agencies"/> has made, and the account made. The real ones are the API tests'.
    /// </summary>
    private sealed class Accounts(Directory agencies) : IUserAccountAdministration, IUserRoleStore, IAccessChangeLock, IAuditWriter
    {
        public const string TemporaryPassword = "Harbor-Lantern-Quiet-42";
        public static readonly Guid NewId = Guid.NewGuid();

        public List<string> Calls { get; } = [];
        public List<IReadOnlyCollection<Guid>> TurnsTaken { get; } = [];
        public int TurnsHeld { get; private set; }
        public List<AuditAccessEntry> Rows { get; } = [];
        public IReadOnlyList<UserAccountRefusal> Refuses { get; set; } = [];
        public bool CreateFails { get; set; }
        public NewUserAccount? Made { get; private set; }
        public IReadOnlyCollection<string> RolesGiven { get; private set; } = [];

        public Task<IReadOnlyList<UserAccountRefusal>> GetNewAccountRefusalsAsync(string firstName, string lastName, string email)
        {
            Calls.Add("Check");
            Assert.Equal(1, TurnsHeld);
            return Task.FromResult(Refuses);
        }

        public Task<UserAccountCreation> CreateAsync(NewUserAccount account)
        {
            Calls.Add("Create");
            Assert.Equal(1, TurnsHeld);
            Assert.Contains(agencies.Created, a => a.Item1 == account.PrimaryAgencyId && a.Item5 == UserId.ToString());
            if (CreateFails)
                throw new TimeoutException("The accounts database did not answer.");
            Made = account;
            return Task.FromResult(new UserAccountCreation([], NewId, TemporaryPassword));
        }

        public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(
            userId == UserId ? new UserRoleAccount(UserId, JurisdictionId, Guid.Empty, true, [RoleNames.Admin], [.. agencies.Created.Select(a => a.Item1)])
            : userId == NewId && Made is { } made ? new UserRoleAccount(NewId, JurisdictionId, made.PrimaryAgencyId, true, [.. RolesGiven], [made.PrimaryAgencyId])
            : null);

        public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
            Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default)
        {
            Assert.Equal(NewId, userId);
            Assert.Equal(1, TurnsHeld);
            RolesGiven = add;
            return Task.FromResult<IReadOnlyList<UserAccountRefusal>>([]);
        }

        public Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default)
        {
            TurnsTaken.Add(agencies);
            TurnsHeld++;
            return Task.FromResult<IAsyncDisposable?>(new Turn(this));
        }

        private sealed class Turn(Accounts accounts) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                accounts.TurnsHeld--;
                return ValueTask.CompletedTask;
            }
        }

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            Rows.Add(entry);
            return Task.CompletedTask;
        }

        public Task<bool> IsProtectedDemoAccountAsync(Guid userId) => Task.FromResult(false);

        // Not setup's.
        public Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId) => throw new NotSupportedException();
        public Task<ManagedUserDto?> FindManageableAsync(Guid userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetAssignableRolesAsync() => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAgencyOptionDto>> GetAgencyOptionsAsync(Guid jurisdictionId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes) => throw new NotSupportedException();
        public Task<UserPasswordReset> ResetPasswordAsync(Guid userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAccountRefusal>> UnlockAsync(Guid userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAccountRefusal>> ResetAuthenticatorAsync(Guid userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserAccountRefusal>> DeleteAsync(Guid userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>The standing roles of the person setting up, which is all setup asks of them.</summary>
    private sealed class CallerRoles : IUserAgencyRoles
    {
        public IReadOnlyList<string> Standing { get; set; } = [RoleNames.Admin];
        public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId) => (agencyId, userId) == (Guid.Empty, UserId) ? Standing : [];
        public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId, DateOnly on) => throw new NotSupportedException();
        public IReadOnlyList<string> RolesForGood(Guid agencyId, Guid userId) => throw new NotSupportedException();
        public IReadOnlyList<string> RolesNowOrLater(Guid agencyId, Guid userId) => throw new NotSupportedException();
        public IReadOnlyDictionary<Guid, IReadOnlyList<string>> RolesOf(Guid agencyId, IReadOnlyCollection<Guid> userIds) => throw new NotSupportedException();
        public IReadOnlyDictionary<Guid, IReadOnlyList<HeldRole>> HoldingsNowOrLater(Guid agencyId, IReadOnlyCollection<Guid> userIds) => throw new NotSupportedException();
    }

    private sealed class Today : IUserOrganization
    {
        private static readonly DateOnly Day = new(2026, 12, 14);
        public DateOnly TodayIn(Guid agencyId) => Day;
        public UserOrganization For(Guid agencyId, Guid userId) => UserOrganization.Unassigned(agencyId, userId, Day);
        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) => UserOrganization.Unassigned(agencyId, userId, on);
        public static System.Collections.Concurrent.ConcurrentBag<Guid> Invalidated { get; } = [];
        public void Invalidate(Guid agencyId) => Invalidated.Add(agencyId);
    }
}
