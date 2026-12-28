using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.AddPermissionConflict;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 1.3R PR 3b (R16, R17), through the real pipeline on SQLite: the roles an agency made for itself travel in its configuration
/// file, are matched by name or made in the agency that imports it, and are named there by the settings that named them; and an import
/// gives no role what the Roles page would refuse the importer.
/// </summary>
public sealed class CustomRoleTransferTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private const string Sergeant = "custom-abcdef123456";
    private const string Volunteer = "custom-000000000001";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();

    public CustomRoleTransferTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddSingleton(_actor);
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.NewGuid()));
        services.AddScoped<ICurrentUserContext, AgencyRoleUser>();
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddScoped<IAgencyNameLookup, NoAgencyNames>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserRoleStore, NoAccountsRoleStore>();
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
        services.AddApplication();
        _provider = services.BuildServiceProvider();

        using var db = CreateDb();
        db.Database.EnsureCreated();
    }

    /// <summary>What the default Supervisor holds of what an administrator holds, and so may give (D37).</summary>
    private static readonly string[] SergeantGrants =
        [.. RoleGrants.StoredDefaults(RoleNames.Supervisor).Intersect(RoleGrants.StoredDefaults(RoleNames.Admin)).Order(StringComparer.Ordinal)];

    private static AgencyRole NightSergeant(Guid agencyId, string key = Sergeant, string name = "Night sergeant", string[]? grants = null) =>
        AgencyRole.CreateCustom(JurisdictionId, agencyId, key, name, "Runs the night shift", RoleNames.Supervisor, grants ?? SergeantGrants,
            RoleGrants.StoredDefaults(RoleNames.Supervisor));

    [Fact]
    public async Task A_role_an_agency_made_travels_with_the_settings_that_name_it_and_is_the_same_role_the_next_time()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        // By the name the agency gave it, in any letter case; the key is what is stored (R16).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "supervisor, night SERGEANT"));
        Assert.Equal($"Supervisor,{Sergeant}", await StoredAsync(AgencyA, ConfigurationKeys.LockTakeoverRoles));
        var choices = (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(c => c.Settings)
            .Single(s => s.Key == ConfigurationKeys.LockTakeoverRoles).AllowedValues!;
        Assert.Equal("Night sergeant", choices.Single(c => c.Code == Sergeant).Label);
        var file = await Send(new ExportAgencyConfigurationQuery());
        var exported = Assert.Single(file.Roles!, r => r.Role == Sergeant);
        Assert.Equal(("Night sergeant", "Runs the night shift", RoleNames.Supervisor, null),
            (exported.Name, exported.Description, exported.BasedOn, exported.Retired));
        Assert.Equal(SergeantGrants.Order(StringComparer.Ordinal), exported.Permissions!.Order(StringComparer.Ordinal));

        // Agency B has a role of its own the file does not hold: it has no row and stays as it is.
        await StoreAsync(AgencyB, AgencyRole.CreateCustom(JurisdictionId, AgencyB, Volunteer, "Volunteer", null, null, [Permissions.IncidentRead], null));
        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.True(preview.CanImport);
        var added = Assert.Single(preview.Rows, r => r.Section == ConfigurationSections.Roles);
        Assert.Equal((ImportRowKind.Add, "Night sergeant"), (added.Kind, added.Title));
        Assert.True(AgencyRoleNames.IsCustomKey(added.Key));
        Assert.NotEqual(Sergeant, added.Key);
        var takeover = preview.Rows.Single(r => r.Key == ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal((ImportRowKind.Add, $"Supervisor,{added.Key}", "Patrol supervisor, Night sergeant"),
            (takeover.Kind, takeover.IncomingValue, takeover.IncomingNames));

        await Send(new ImportAgencyConfigurationCommand(file, ConfigurationSections.All, preview.BaseFingerprint));

        var made = Assert.Single(await RolesOfAsync(AgencyB), r => r.RoleName != Volunteer);
        Assert.Equal((added.Key, true, "Night sergeant", "Runs the night shift", RoleNames.Supervisor),
            (made.RoleName, made.IsCustom, made.DisplayName, made.Description, made.BasedOn));
        Assert.True(RoleGrants.Stored(RoleGrants.Held(made)).SetEquals(SergeantGrants));
        // What its default holds and the file's agency left out was that agency's choice, not something the default gained since (R9).
        Assert.Empty(PendingDefaults.Of(made.RoleName, made));
        Assert.Equal($"Supervisor,{added.Key}", await StoredAsync(AgencyB, ConfigurationKeys.LockTakeoverRoles));
        Assert.Contains(await RoleMessagesAsync(AgencyB), m => m.StartsWith($"Role {added.Key} (\"Night sergeant\")", StringComparison.Ordinal));
        // The agency's cached roles were dropped, so it is one of them at once.
        Assert.Contains(added.Key, Roles().ActiveRoles(AgencyB));
        Assert.True(Roles().IsGranted(AgencyB, Guid.NewGuid(), Permissions.IncidentRead, r => r == added.Key));

        var again = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.Equal((added.Key, ImportRowKind.Unchanged), (Assert.Single(again.Rows, r => r.Section == ConfigurationSections.Roles) is var row ? (row.Key, row.Kind) : default));
        Assert.Equal(ImportRowKind.Unchanged, again.Rows.Single(r => r.Key == ConfigurationKeys.LockTakeoverRoles).Kind);
        var volunteer = (await RolesOfAsync(AgencyB)).Single(r => r.RoleName == Volunteer);
        Assert.Equal((Permissions.IncidentRead, false), (volunteer.Permissions, volunteer.IsRetired));
    }

    [Fact]
    public async Task A_role_of_the_same_name_takes_the_files_permissions_and_keeps_its_own_name_and_description()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Night sergeant"));
        var file = await Send(new ExportAgencyConfigurationQuery());
        var own = AgencyRole.CreateCustom(JurisdictionId, AgencyB, Volunteer, "NIGHT Sergeant", "Ours", null, [Permissions.IncidentRead, Permissions.NameRead], null);
        await StoreAsync(AgencyB, own);

        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        var row = Assert.Single(preview.Rows, r => r.Section == ConfigurationSections.Roles);
        Assert.Equal((Volunteer, "NIGHT Sergeant", ImportRowKind.Change), (row.Key, row.Title, row.Kind));
        Assert.Contains("your agency's description stays", row.Reason);

        await Send(new ImportAgencyConfigurationCommand(file, ConfigurationSections.All, preview.BaseFingerprint));
        var changed = Assert.Single(await RolesOfAsync(AgencyB));
        Assert.Equal((Volunteer, "NIGHT Sergeant", "Ours", null), (changed.RoleName, changed.DisplayName, changed.Description, changed.BasedOn));
        Assert.True(RoleGrants.Stored(RoleGrants.Held(changed)).SetEquals(SergeantGrants));
        Assert.Equal(Volunteer, await StoredAsync(AgencyB, ConfigurationKeys.LockTakeoverRoles));

        // Only the settings chosen: a setting still names the agency's role of that name.
        ActIn(AgencyB);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Supervisor"));
        var settingsOnly = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Settings]));
        Assert.Equal((ImportRowKind.Change, Volunteer, "Patrol supervisor", "NIGHT Sergeant"),
            settingsOnly.Rows.Single(r => r.Key == ConfigurationKeys.LockTakeoverRoles) is var s ? (s.Kind, s.IncomingValue, s.CurrentNames, s.IncomingNames) : default);
    }

    [Fact]
    public async Task An_import_makes_no_role_holding_what_the_importer_does_not_nor_wider_than_they_hold_it()
    {
        await StoreAsync(AgencyA,
            NightSergeant(AgencyA, grants: [Permissions.IncidentRead, Permissions.RestrictedSensitive]),
            NightSergeant(AgencyA, Volunteer, "Day sergeant", [Permissions.IncidentRead]));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery());

        // An administrator of agency B who reads incidents for their unit only.
        var admin = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Admin);
        admin.SetPermissions([.. RoleGrants.StoredDefaults(RoleNames.Admin).Where(p => p != Permissions.IncidentRead), $"{Permissions.IncidentRead}@unit"],
            RoleGrants.StoredDefaults(RoleNames.Admin));
        await StoreAsync(AgencyB, admin);
        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Roles]));

        Assert.False(preview.CanImport);
        var night = preview.Rows.Single(r => r.Title == "Night sergeant");
        Assert.Equal(ImportRowKind.Refused, night.Kind);
        Assert.Contains(Permissions.RestrictedSensitive, night.Reason);
        var day = preview.Rows.Single(r => r.Title == "Day sergeant");
        Assert.Equal(ImportRowKind.Refused, day.Kind);
        Assert.Contains("incident.read at agency scope (you hold it at unit)", day.Reason);

        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new ImportAgencyConfigurationCommand(file, [ConfigurationSections.Roles], preview.BaseFingerprint)));
        Assert.Equal(RoleNames.Admin, Assert.Single(await RolesOfAsync(AgencyB)).RoleName);
    }

    [Fact]
    public async Task An_importer_who_holds_their_role_until_a_date_makes_no_role_and_a_preview_from_before_is_stale()
    {
        // 1.3R PR 5b (R13): a role made by a file keeps what it holds, so nobody passes on for good what they hold for a while.
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with { Sections = [ConfigurationSections.Roles] };
        ActIn(AgencyB);
        var before = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.True(before.CanImport);

        _actor.UntilADate = true;
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, file.Sections, before.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        var row = Assert.Single((await Send(new PreviewAgencyConfigurationImportQuery(file))).Rows);
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("which you do not hold yourself, or hold only until a date", row.Reason);
        Assert.Empty(await RolesOfAsync(AgencyB));
    }

    [Fact]
    public async Task A_role_made_by_a_file_never_takes_a_key_somebody_is_still_assigned()
    {
        // The demo's reset empties the roles and keeps the accounts (1.3R PR 5b): whoever had the old role would hold the new one at once.
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with { Sections = [ConfigurationSections.Roles] };
        ActIn(AgencyB);
        // The key a role of that name gets here, the same each time.
        var key = Assert.Single((await Send(new PreviewAgencyConfigurationImportQuery(file))).Rows).Key;
        ((NoRoleAssignments)_provider.GetRequiredService<IRoleAssignments>()).Named.Add(key);

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));

        var made = Assert.Single(await RolesOfAsync(AgencyB));
        Assert.Equal("Night sergeant", made.DisplayName);
        Assert.NotEqual(key, made.RoleName);
        Assert.Equal(Assert.Single(preview.Rows).Key, made.RoleName);
    }

    [Fact]
    public async Task Restricted_access_a_role_is_given_is_said_on_its_row_and_confirmed_by_the_import()
    {
        // R10: what the Roles page asks to confirm, the preview's row says.
        await StoreAsync(AgencyA, NightSergeant(AgencyA, grants: [Permissions.IncidentRead, Permissions.RestrictedJuvenile]));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with { Sections = [ConfigurationSections.Roles] };
        file = file with
        {
            Roles = [.. file.Roles!, new ExportedRole(RoleNames.Dispatcher, [.. RoleGrants.StoredDefaults(RoleNames.Dispatcher), Permissions.RestrictedJuvenile])],
        };
        await AdminOfBAlsoHoldsAsync(Permissions.RestrictedJuvenile);
        ActIn(AgencyB);

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        var given = preview.Rows.Where(r => r.Kind is ImportRowKind.Add or ImportRowKind.Change).ToList();
        Assert.Equal(["Dispatcher", "Night sergeant"], given.Select(r => r.Title).Order(StringComparer.Ordinal));
        // First on the row, before anything it says of the file.
        Assert.All(given, r => Assert.StartsWith("Importing it confirms restricted access this role is given", r.Reason));
        Assert.EndsWith("It is based on Patrol supervisor: a reset gives it what that role holds by default, and what a later version adds to that "
            + "default is offered to it. Its description: \"Runs the night shift\"", given.Single(r => r.Title == "Night sergeant").Reason);

        // Held to what the preview said: a plan that opens it is not the plan of someone who was not told.
        var unsaid = await Send(new PreviewAgencyConfigurationImportQuery(file with
        {
            Roles = [.. file.Roles!.Select(r => r with { Permissions = [.. r.Permissions!.Where(p => p != Permissions.RestrictedJuvenile)] })],
        }));
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, file.Sections, unsaid.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);

        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));
        var messages = await RoleMessagesAsync(AgencyB);
        Assert.Contains(messages, m => m.Contains("(\"Night sergeant\")") && m.Contains($"confirmed as restricted access or limited to units: {Permissions.RestrictedJuvenile}"));
        Assert.Contains(messages, m => m.StartsWith("Role Dispatcher changed (confirmed as restricted access or limited to units: restricted.juvenile)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_role_left_alone_under_a_key_that_is_another_roles_here_says_nothing_of_that_role()
    {
        // The file's retired role has the key of this agency's own Day sergeant, which another role of the file is, by its name.
        await StoreAsync(AgencyB, NightSergeant(AgencyB, Sergeant, "Day sergeant", [Permissions.IncidentRead]));
        await AdminOfBAlsoHoldsAsync(Permissions.RestrictedJuvenile);
        ActIn(AgencyB);
        var file = await Send(new ExportAgencyConfigurationQuery()) with
        {
            Roles =
            [
                new ExportedRole(Sergeant, [Permissions.IncidentRead], "Old sergeant", Retired: true),
                new ExportedRole(Volunteer, [Permissions.IncidentRead, Permissions.RestrictedJuvenile], "Day sergeant"),
            ],
            Sections = [ConfigurationSections.Roles],
        };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));

        Assert.Equal("Retired in the file's agency, so it is not made here.", preview.Rows.Single(r => r.Title == "Old sergeant").Reason);
        Assert.StartsWith("Importing it confirms restricted access", preview.Rows.Single(r => r.Title == "Day sergeant").Reason);
    }

    [Fact]
    public async Task What_unit_scope_taken_back_opens_is_judged_by_the_roles_the_file_leaves()
    {
        // The file gives a role internal records for its unit and takes unit scope back in the same import, so the role holds them
        // agency-wide from then on. No role of the agency holds them by unit before.
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery());
        file = file with
        {
            Roles = [new ExportedRole(Sergeant, [Permissions.IncidentRead, $"{Permissions.RestrictedInternal}@unit"], "Night sergeant")],
            Settings = [.. file.Settings!.Where(s => s.Key != ConfigurationKeys.OrganizationScope), new ExportedSetting(ConfigurationKeys.OrganizationScope, OrganizationScopes.AgencyWide)],
        };
        await AdminOfBAlsoHoldsAsync(Permissions.RestrictedInternal);
        ActIn(AgencyB);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));

        // Admin of B, left out of the file, goes back to its defaults, which hold no internal records.
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));

        var scope = preview.Rows.Single(r => r.Key == ConfigurationKeys.OrganizationScope);
        Assert.Equal(ImportRowKind.Change, scope.Kind);
        Assert.Contains("Importing it confirms restricted access", scope.Reason);
        var internalAffairs = PermissionCatalog.Describe(Permissions.RestrictedInternal).Description;
        Assert.Contains(internalAffairs, scope.Reason);
        // With the roles left as they are, the same move does not open internal records.
        var settingsOnly = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Settings]));
        Assert.DoesNotContain(internalAffairs, settingsOnly.Rows.Single(r => r.Key == ConfigurationKeys.OrganizationScope).Reason ?? "");
    }

    [Fact]
    public async Task A_separation_rule_the_agency_enforces_refuses_a_new_role_by_its_name_in_the_preview_and_the_import()
    {
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with
        {
            Roles = [new ExportedRole(Sergeant, [Permissions.IncidentRead, Permissions.IncidentApprove, Permissions.IncidentVoid], "Night sergeant")],
        };
        await AdminOfBAlsoHoldsAsync(Permissions.IncidentApprove, Permissions.IncidentVoid);
        ActIn(AgencyB);
        var allowed = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Roles]));
        Assert.Equal(ImportRowKind.Add, allowed.Rows.Single(r => r.Title == "Night sergeant").Kind);
        await Send(new AddPermissionConflictCommand(Permissions.IncidentApprove, Permissions.IncidentVoid, SeparationModes.Enforce));

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [ConfigurationSections.Roles]));
        var row = preview.Rows.Single(r => r.Title == "Night sergeant");
        Assert.False(preview.CanImport);
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("the Night sergeant role can't hold", row.Reason);
        Assert.DoesNotContain(row.Key, row.Reason!);

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Send(new ImportAgencyConfigurationCommand(file, [ConfigurationSections.Roles], preview.BaseFingerprint)));
        Assert.Equal(row.Reason, refused.Message);
        Assert.DoesNotContain(await RolesOfAsync(AgencyB), r => r.IsCustom);
    }

    [Fact]
    public async Task A_retired_role_is_neither_made_nor_retired_nor_reinstated()
    {
        var at = new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);
        var retired = NightSergeant(AgencyA);
        retired.Retire(at);
        await StoreAsync(AgencyA, retired, NightSergeant(AgencyA, Volunteer, "Day sergeant"));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with { Sections = [ConfigurationSections.Roles] };
        Assert.True(file.Roles!.Single(r => r.Role == Sergeant).Retired);

        // B has neither: the retired one is not made. Then B has both, retired the other way round: both are left as they are.
        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        var notMade = preview.Rows.Single(r => r.Title == "Night sergeant");
        Assert.Equal((ImportRowKind.Skipped, Sergeant, "Your agency has made no role of this name"), (notMade.Kind, notMade.Key, notMade.CurrentValue));
        Assert.Equal(ImportRowKind.Add, preview.Rows.Single(r => r.Title == "Day sergeant").Kind);

        var day = NightSergeant(AgencyB, "custom-day000000001", "Day sergeant", [Permissions.IncidentRead]);
        day.Retire(at);
        await StoreAsync(AgencyB, day, NightSergeant(AgencyB, "custom-night0000001", grants: [Permissions.IncidentRead]));
        preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.All(preview.Rows, r => Assert.Equal((ImportRowKind.Skipped, "The agency's own permissions"), (r.Kind, r.CurrentValue)));
        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));
        var roles = await RolesOfAsync(AgencyB);
        Assert.Equal([true, false], roles.OrderBy(r => r.DisplayName, StringComparer.Ordinal).Select(r => r.IsRetired));
        Assert.All(roles, r => Assert.Equal(Permissions.IncidentRead, r.Permissions));
    }

    [Fact]
    public async Task A_role_made_deleted_or_renamed_since_the_preview_makes_the_import_stale()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        var file = await Send(new ExportAgencyConfigurationQuery()) with { Sections = [ConfigurationSections.Roles] };
        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));

        await StoreAsync(AgencyB, NightSergeant(AgencyB, Volunteer, "Night Sergeant", [Permissions.IncidentRead]));

        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        Assert.Equal(Permissions.IncidentRead, Assert.Single(await RolesOfAsync(AgencyB)).Permissions);

        // The role the file's now matches is renamed, then deleted, after a preview: each time the file would do something else.
        async Task StaleAfterAsync(Action<AgencyRole> meanwhile)
        {
            var before = await Send(new PreviewAgencyConfigurationImportQuery(file));
            Assert.Equal(ImportRowKind.Change, Assert.Single(before.Rows).Kind);
            await using (var db = CreateDb())
            {
                meanwhile(await db.AgencyRoles.SingleAsync(r => r.RoleName == Volunteer));
                await db.SaveChangesAsync();
            }
            Roles().Invalidate(AgencyB);
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ImportAgencyConfigurationCommand(file, file.Sections, before.BaseFingerprint)));
            Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, refused.Code);
        }
        await StaleAfterAsync(r => r.Rename("Day sergeant", null));
        await using (var db = CreateDb())
        {
            (await db.AgencyRoles.SingleAsync(r => r.RoleName == Volunteer)).Rename("Night sergeant", null);
            await db.SaveChangesAsync();
        }
        Roles().Invalidate(AgencyB);
        await StaleAfterAsync(r => r.SoftDelete(Guid.NewGuid()));
        Assert.Equal(Permissions.IncidentRead, Assert.Single(await RolesOfAsync(AgencyB)).Permissions);
    }

    [Fact]
    public async Task A_setting_names_an_active_role_of_the_agency_only()
    {
        var retired = NightSergeant(AgencyA, Volunteer, "Old sergeant");
        retired.Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, retired, NightSergeant(AgencyA), NightSergeant(AgencyA, "custom-reader000001", "Reader", [Permissions.IncidentRead]));
        ActIn(AgencyA);

        async Task RefusedAsync(string value, string because)
        {
            var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, value)));
            Assert.Contains(because, refused.Message);
        }
        await RefusedAsync("Old sergeant", "Old sergeant is retired in this agency");
        await RefusedAsync(Volunteer, "Old sergeant is retired in this agency");
        await RefusedAsync("Morning sergeant", "Morning sergeant");
        await RefusedAsync("custom-zzzzzzzzzzzz", "custom-zzzzzzzzzzzz is not one of this agency's roles");
        // The setting's own rule stands for a role the agency made, which is refused by its name.
        await RefusedAsync("Night sergeant,Reader", "Reader cannot edit records");
        Assert.Null(await StoredAsync(AgencyA, ConfigurationKeys.LockTakeoverRoles));

        // Another agency's role is no role here, by key or by name.
        ActIn(AgencyB);
        await RefusedAsync(Sergeant, "is not one of this agency's roles");
        await RefusedAsync("Night sergeant", "Night sergeant");
    }

    [Fact]
    public async Task A_setting_takes_each_role_by_the_name_the_agency_gives_it_a_default_role_included()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        // As the settings screen labels them.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "patrol supervisor; Night Sergeant"));
        Assert.Equal($"Supervisor,{Sergeant}", await StoredAsync(AgencyA, ConfigurationKeys.LockTakeoverRoles));

        // Renamed, it is known by the new name and no longer by the code's; its key always works.
        var supervisor = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Supervisor);
        supervisor.Rename("Shift sergeant", null);
        await StoreAsync(AgencyA, supervisor);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Shift sergeant"));
        Assert.Equal("Supervisor", await StoredAsync(AgencyA, ConfigurationKeys.LockTakeoverRoles));
        var old = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Patrol supervisor")));
        Assert.Contains("\"Patrol supervisor\" is not one of the agency's roles", old.Message);
        // No agency calls a role by Super's name.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, RoleNames.DisplayName(RoleNames.Super))));
    }

    [Fact]
    public async Task Who_may_prepare_public_outputs_names_an_active_role_of_the_agencys_own_that_holds_what_it_takes()
    {
        string[] prepares = [Permissions.IncidentRead, Permissions.ReportsPublic, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive];
        var retired = NightSergeant(AgencyB, Volunteer, "Old press officer", prepares);
        retired.Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyB, retired, NightSergeant(AgencyB, name: "Press officer", grants: prepares), NightSergeant(AgencyB, "custom-reader000001", "Reader", [Permissions.IncidentRead]));
        // Whoever changes this setting holds reports.public.
        await AdminOfBAlsoHoldsAsync(prepares);
        ActIn(AgencyB);
        Task SetAsync(string value) => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PublicOutputPreparerRoles, value));

        await SetAsync("command staff, press officer");
        Assert.Equal($"Command,{Sergeant}", await StoredAsync(AgencyB, ConfigurationKeys.PublicOutputPreparerRoles));

        // Somebody outside them is told who may, by name.
        await using (var db = CreateDb())
        {
            var outside = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await PublicOutputAccess.RequirePreparerRoleAsync(
                db, new AgencyRoleUser(_actor, Roles()), AgencyB, await ReportSettings.ReadAsync(db, AgencyB, CancellationToken.None), CancellationToken.None));
            Assert.StartsWith("Only Command staff, Press officer may prepare", outside.Message);
        }

        Assert.Contains("Old press officer is retired in this agency", (await Assert.ThrowsAsync<ValidationException>(() => SetAsync(Volunteer))).Message);
        Assert.Contains("Reader does not hold", (await Assert.ThrowsAsync<ValidationException>(() => SetAsync("Reader"))).Message);
        Assert.Equal($"Command,{Sergeant}", await StoredAsync(AgencyB, ConfigurationKeys.PublicOutputPreparerRoles));
    }

    [Fact]
    public async Task Roles_given_by_name_are_measured_by_the_keys_that_are_stored()
    {
        // Ten names of 60 characters are over the column's 500; their keys are not.
        var roles = Enumerable.Range(0, 30)
            .Select(i => NightSergeant(AgencyA, $"custom-long{i:D8}", $"Sergeant {i:D2} ".PadRight(AgencyRole.DisplayNameMaxLength, 'x'))).ToArray();
        await StoreAsync(AgencyA, roles);
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, string.Join(",", roles.Take(10).Select(r => r.DisplayName))));
        Assert.Equal(string.Join(",", roles.Take(10).Select(r => r.RoleName)), await StoredAsync(AgencyA, ConfigurationKeys.LockTakeoverRoles));

        var tooMany = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, string.Join(",", roles.Select(r => r.DisplayName)))));
        Assert.Contains("Name fewer roles", tooMany.Message);
    }

    [Fact]
    public async Task A_role_of_the_agencys_own_that_a_setting_names_cannot_be_retired()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, $"Supervisor,{Sergeant}"));
        var version = Assert.Single(await RolesOfAsync(AgencyA)).Version;

        var named = await Assert.ThrowsAsync<RoleInUseException>(() => Send(new RetireAgencyRoleCommand(Sergeant, version)));
        Assert.Equal([ConfigurationKeys.LockTakeoverRoles], named.Settings);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, "Supervisor"));
        await Send(new RetireAgencyRoleCommand(Sergeant, version));
        Assert.True(Assert.Single(await RolesOfAsync(AgencyA)).IsRetired);
    }

    [Fact]
    public async Task A_setting_of_the_file_that_names_a_role_this_agency_retired_is_refused_saying_so()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA));
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, $"Supervisor,{Sergeant}"));
        var file = await Send(new ExportAgencyConfigurationQuery());

        var retired = NightSergeant(AgencyB, Volunteer);
        retired.Retire(new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyB, retired);
        ActIn(AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        var takeover = preview.Rows.Single(r => r.Key == ConfigurationKeys.LockTakeoverRoles);
        Assert.False(preview.CanImport);
        Assert.Equal(ImportRowKind.Refused, takeover.Kind);
        Assert.Contains("Night sergeant is retired in this agency", takeover.Reason);
    }

    [Fact]
    public async Task A_name_that_could_pass_for_other_roles_reads_as_one_roles_name()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA, name: "Supervisor, Admin"));
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, Sergeant));
        var file = await Send(new ExportAgencyConfigurationQuery());

        ActIn(AgencyB);
        var takeover = (await Send(new PreviewAgencyConfigurationImportQuery(file))).Rows.Single(r => r.Key == ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal("the role \"Supervisor, Admin\"", takeover.IncomingNames);

        // In a refusal too: the role that cannot take over is that one, not the two it could be read as.
        await StoreAsync(AgencyA, NightSergeant(AgencyA, Volunteer, "Officer; Records", [Permissions.IncidentRead]));
        ActIn(AgencyA);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, Volunteer)));
        Assert.Contains("the role \"Officer; Records\" cannot edit records", refused.Message);
    }

    [Fact]
    public async Task Whoever_cannot_change_a_setting_is_told_only_the_roles_it_names()
    {
        await StoreAsync(AgencyA, NightSergeant(AgencyA), NightSergeant(AgencyA, Volunteer, "Internal affairs detective"));
        ActIn(AgencyA);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTakeoverRoles, Sergeant));
        async Task<List<string>> ChoicesAsync() => (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(c => c.Settings)
            .Single(s => s.Key == ConfigurationKeys.LockTakeoverRoles).AllowedValues.Select(c => c.Code).ToList();
        Assert.Contains(Volunteer, await ChoicesAsync());

        _actor.Role = RoleNames.Officer;
        // The value it has and the default it would go back to.
        Assert.Equal([RoleNames.Admin, RoleNames.Supervisor, Sergeant], (await ChoicesAsync()).Order(StringComparer.Ordinal));
    }

    private void ActIn(Guid agencyId) => _actor.AgencyId = agencyId;

    // Agency B's Admin role, edited directly, to hold what the test gives another role (D37), and nothing else new.
    private Task AdminOfBAlsoHoldsAsync(params string[] permissions)
    {
        var admin = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Admin);
        admin.SetPermissions([.. RoleGrants.StoredDefaults(RoleNames.Admin).Union(permissions)], RoleGrants.StoredDefaults(RoleNames.Admin));
        return StoreAsync(AgencyB, admin);
    }

    private async Task StoreAsync(Guid agencyId, params AgencyRole[] rows)
    {
        var previous = _actor.AgencyId;
        ActIn(agencyId);
        await using (var db = CreateDb())
        {
            foreach (var row in rows)
                row.ClearDomainEvents();
            db.AgencyRoles.AddRange(rows);
            await db.SaveChangesAsync();
        }
        ActIn(previous);
        Roles().Invalidate(agencyId);
    }

    private async Task<List<AgencyRole>> RolesOfAsync(Guid agencyId)
    {
        await using var db = CreateDb();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().Where(r => r.AgencyId == agencyId).ToListAsync();
    }

    private async Task<string?> StoredAsync(Guid agencyId, string key)
    {
        await using var db = CreateDb();
        return await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == key && !c.IsDeleted).Select(c => c.Value).SingleOrDefaultAsync();
    }

    private async Task<List<string>> RoleMessagesAsync(Guid agencyId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AgencyId == agencyId && a.RecordType == "Role").Select(a => a.Message).ToListAsync();
    }

    private IAgencyRolePermissions Roles() => _provider.GetRequiredService<IAgencyRolePermissions>();

    private AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Actor
    {
        public Guid AgencyId { get; set; } = AgencyA;
        public string Role { get; set; } = RoleNames.Admin;

        /// <summary>Whether the role is held only until a date (roadmap 1.3R PR 5b).</summary>
        public bool UntilADate { get; set; }
        public Guid UserId { get; } = Guid.NewGuid();
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>Somebody of the agency they act in, an administrator unless the test says otherwise, holding what that role holds there.</summary>
    private sealed class AgencyRoleUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == actor.Role;
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, actor.UserId, permission, IsInRole);
        public PermissionScope? ScopeOf(string permission) => roles.ScopeOf(actor.AgencyId, actor.UserId, permission, IsInRole);
        public bool HoldsRoleForGood(string roleName) => IsInRole(roleName) && !actor.UntilADate;
        public PermissionScope? ScopeForGood(string permission) => roles.ScopeOf(actor.AgencyId, actor.UserId, permission, HoldsRoleForGood);
        public bool IsDemoUser => false;
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }
}
