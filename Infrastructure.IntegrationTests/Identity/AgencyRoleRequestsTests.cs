using FluentValidation;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.CreateAgencyRole;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.ResetAgencyRole;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Commands.UpdateAgencyRole;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R PR 3a, second part, through the real pipeline on SQLite: create and copy (R1 to R4, R18) as grants held to D37
/// and R10; rename and describe (R4); retire (R5: never <c>Admin</c>, nor a role someone holds or a setting names, the
/// setting's default included) and reinstate (D37 and R10 when anyone holds the role); a custom role's reset row; and Super's
/// reset of a retired role. Who holds a role comes from the harness's accounts (<see cref="HoldersRoleStore"/>).
/// </summary>
public sealed class AgencyRoleRequestsTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly HoldersRoleStore _holders = new();
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();
    private readonly TestRecordsCustodians _custodians = new();

    public AgencyRoleRequestsTests()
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
        services.AddSingleton<IRecordsCustodians>(_custodians);
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserRoleStore>(_holders);
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_role_made_empty_is_custom_named_held_by_nobody_listed_and_recorded()
    {
        var created = await Send(new CreateAgencyRoleCommand("  Volunteer ", " Helps at events ", null, null, false));

        Assert.True(AgencyRoleNames.IsCustomKey(created.Role), created.Role);
        var row = await RowAsync(created.Role);
        Assert.Equal((AgencyRoleKind.Custom, "Volunteer", "Helps at events", (string?)null, ""),
            (row.Kind, row.DisplayName, row.Description, row.BasedOn, row.Permissions));
        Assert.Equal(row.Version, created.Version);
        Assert.Contains(created.Role, Roles().ActiveRoles(AgencyA));
        Assert.Empty(Roles().For(AgencyA, created.Role));

        var listed = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == created.Role);
        Assert.Equal(("Custom", "Volunteer", false), (listed.Kind, listed.DisplayName, listed.IsRetired));
        Assert.Equal([$"Role {created.Role} (\"Volunteer\") created: holds nothing."], await RoleMessagesAsync("Created"));

        // Another agency does not have it.
        ActAs(RoleNames.Admin, AgencyB);
        Assert.DoesNotContain(await Send(new GetAgencyRolesQuery()), r => r.Name == created.Role);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateAgencyRoleCommand(created.Role, "Helper", null, created.Version)));
    }

    [Fact]
    public async Task A_copy_holds_the_sources_grants_as_held_now_and_is_based_on_its_default()
    {
        // The Analyst role: Admin holds all of it, which is not so of Officer since lookups (1G.1, D6).
        var analyst = await Send(new CreateAgencyRoleCommand("Second analyst", null, RoleNames.Analyst, null, false));
        var row = await RowAsync(analyst.Role);
        Assert.Equal(RoleNames.Analyst, row.BasedOn);
        Assert.True(RoleGrants.Held(analyst.Role, row).OrderBy(g => g.Key).SequenceEqual(RoleGrants.Held(RoleNames.Analyst, null).OrderBy(g => g.Key)));
        Assert.True(row.DefaultsSeenGrants!.SetEquals(RoleGrants.StoredDefaults(RoleNames.Analyst)));
        Assert.StartsWith($"Role {analyst.Role} (\"Second analyst\") created, copied from Analyst, based on Analyst: holds ", (await RoleMessagesAsync("Created")).Single());

        // A copy of a custom role is based on the default that role is based on; grants given replace the source's.
        var copy = await Send(new CreateAgencyRoleCommand("Third analyst", null, analyst.Role,
            [new RoleGrantInput(Permissions.IncidentRead, "agency")], false));
        var copied = await RowAsync(copy.Role);
        Assert.Equal((RoleNames.Analyst, Permissions.IncidentRead), (copied.BasedOn, copied.Permissions));
    }

    [Fact]
    public async Task A_copy_is_a_grant_refused_naming_what_the_editor_does_not_hold()
    {
        var source = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Youth detective", null, RoleNames.Investigator,
            [Permissions.IncidentRead, Permissions.RestrictedJuvenile], null);
        await StoreAsync(AgencyA, source);

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CreateAgencyRoleCommand("Youth detective two", null, source.RoleName, null, true)));
        Assert.Contains(Permissions.RestrictedJuvenile, refused.Message);
        Assert.Empty(await RoleMessagesAsync("Created"));

        // Without what it lacks, the copy is made.
        var made = await Send(new CreateAgencyRoleCommand("Youth detective two", null, source.RoleName,
            [new RoleGrantInput(Permissions.IncidentRead, "agency")], false));
        Assert.Equal(Permissions.IncidentRead, (await RowAsync(made.Role)).Permissions);
    }

    [Fact]
    public async Task Somebody_who_holds_their_role_until_a_date_puts_nothing_into_one_and_may_still_take_out()
    {
        // 1.3R PR 5b (D37 over time, R13): a role keeps what is put into it, so an acting administrator would pass it on for good.
        await StoreAsync(AgencyA, AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Front desk", null, null,
            [Permissions.IncidentRead, Permissions.ConfigRead], null));
        _actor.UntilADate = true;

        var made = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CreateAgencyRoleCommand("Second desk", null, "custom-abcdef123456", null, false)));
        Assert.Contains(Permissions.IncidentRead, made.Message);
        var widened = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAgencyRoleGrantsCommand("custom-abcdef123456",
            [new(Permissions.IncidentRead, "agency"), new(Permissions.ConfigRead, "agency"), new(Permissions.AdminUsers, "agency")], 1, true)));
        Assert.Contains(Permissions.AdminUsers, widened.Message);

        // Taking out gives nobody anything, and an empty role holds nothing.
        await Send(new SetAgencyRoleGrantsCommand("custom-abcdef123456", [new(Permissions.IncidentRead, "agency")], 1, false));
        Assert.Equal(Permissions.IncidentRead, (await RowAsync("custom-abcdef123456")).Permissions);
        Assert.Equal("", (await RowAsync((await Send(new CreateAgencyRoleCommand("Second desk", null, null, null, false))).Role)).Permissions ?? "");
    }

    [Fact]
    public async Task Restricted_access_in_a_new_role_needs_the_confirmation_and_its_row_names_it()
    {
        await AdminAlsoHoldsAsync(Permissions.RestrictedJuvenile);
        List<RoleGrantInput> grants = [new(Permissions.IncidentRead, "agency"), new(Permissions.RestrictedJuvenile, "agency")];

        var refused = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new CreateAgencyRoleCommand("Youth officer", null, null, grants, false)));
        Assert.Equal([Permissions.RestrictedJuvenile], refused.Permissions);

        var made = await Send(new CreateAgencyRoleCommand("Youth officer", null, null, grants, true));
        Assert.Contains(Permissions.RestrictedJuvenile, Roles().For(AgencyA, made.Role));
        Assert.StartsWith($"Role {made.Role} (\"Youth officer\") created (confirmed as restricted access or limited to units: restricted.juvenile): ",
            (await RoleMessagesAsync("Created")).Single());
    }

    [Fact]
    public async Task A_name_another_role_of_the_agency_has_is_refused_case_ignored_retired_ones_included()
    {
        var first = await Send(new CreateAgencyRoleCommand("Reserve officer", null, null, null, false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateAgencyRoleCommand("RESERVE OFFICER", null, null, null, false)));

        await Send(new RetireAgencyRoleCommand(first.Role, first.Version));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateAgencyRoleCommand("reserve officer", null, null, null, false)));
        Assert.Contains("retired", refused.Message);

        // A default role's key or code name is refused by its form; another agency may use the name.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateAgencyRoleCommand("supervisor", null, null, null, false)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateAgencyRoleCommand("Reserve \"officer\"", null, null, null, false)));
        ActAs(RoleNames.Admin, AgencyB);
        await Send(new CreateAgencyRoleCommand("Reserve officer", null, null, null, false));
    }

    [Fact]
    public async Task An_agency_has_at_most_fifty_roles_of_its_own_retired_ones_included()
    {
        var rows = Enumerable.Range(1, AgencyRoleNames.MaxCustomRoles)
            .Select(i => AgencyRole.CreateCustom(JurisdictionId, AgencyA, $"custom-{i:D12}", $"Role {i}", null, null, [], null))
            .ToArray();
        rows[0].Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, rows);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateAgencyRoleCommand("One more", null, null, null, false)));
        Assert.Contains("50", refused.Message);
    }

    [Fact]
    public async Task Renaming_names_and_describes_a_role_and_a_default_role_gets_the_codes_back()
    {
        var version = await Send(new UpdateAgencyRoleCommand(RoleNames.Officer, "Deputy", "Patrol deputies", 0));
        Assert.Equal("Deputy", Roles().NameOf(AgencyA, RoleNames.Officer));
        var row = await RowAsync(RoleNames.Officer);
        Assert.Equal((AgencyRoleKind.Default, "Deputy", "Patrol deputies", (string?)null), (row.Kind, row.DisplayName, row.Description, row.Permissions));

        // Another role may not take the name; a stale version is refused; and clearing it gives the code's back.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateAgencyRoleCommand("deputy", null, null, null, false)));
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateAgencyRoleCommand(RoleNames.Officer, "Patrol deputy", null, 0)));
        Assert.Equal(Modules.Records.Application.Roles.Commands.AgencyRoleWriter.ChangedMeanwhile, stale.Message);
        // Sent back as the code names and describes it, as a form shows it, it keeps nothing of its own either.
        await Send(new UpdateAgencyRoleCommand(RoleNames.Officer, RoleNames.DisplayName(RoleNames.Officer), PermissionCatalog.DescribeRole(RoleNames.Officer), version));
        row = await RowAsync(RoleNames.Officer);
        Assert.Null(row.DisplayName);
        Assert.Null(row.Description);
        Assert.Equal(RoleNames.DisplayName(RoleNames.Officer), Roles().NameOf(AgencyA, RoleNames.Officer));

        var messages = await RoleMessagesAsync("Renamed");
        Assert.Equal(2, messages.Count);
        Assert.Equal($"Role Officer renamed: name \"{RoleNames.DisplayName(RoleNames.Officer)}\" to \"Deputy\"; description set to \"Patrol deputies\".", messages[0]);
        Assert.Equal($"Role Officer renamed: name \"Deputy\" to \"{RoleNames.DisplayName(RoleNames.Officer)}\"; description cleared (was \"Patrol deputies\").", messages[1]);

        // A custom role always has a name; a key the agency does not have is not found.
        var reserve = await Send(new CreateAgencyRoleCommand("Reserve officer", null, null, null, false));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new UpdateAgencyRoleCommand(reserve.Role, " ", null, reserve.Version)));

        // A description alone names the role by key and name, and what the description was (round 2 of #714's review).
        var described = await Send(new UpdateAgencyRoleCommand(reserve.Role, "Reserve officer", "Volunteers", reserve.Version));
        await Send(new UpdateAgencyRoleCommand(reserve.Role, "Reserve officer", "Volunteer officers", described));
        Assert.Equal(
            [
                $"Role {reserve.Role} (\"Reserve officer\") described: description set to \"Volunteers\".",
                $"Role {reserve.Role} (\"Reserve officer\") described: description changed to \"Volunteer officers\" (was \"Volunteers\").",
            ],
            (await RoleMessagesAsync("Renamed")).Skip(2));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateAgencyRoleCommand("custom-zzzzzzzzzzzz", "Helper", null, 0)));
        Assert.Equal(Modules.Records.Application.Roles.Commands.AgencyRoleWriter.RoleNotFound, missing.Message);
    }

    [Fact]
    public async Task Retiring_is_refused_for_Admin_for_a_role_someone_holds_and_for_one_a_setting_names_by_default()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Admin, 0)));

        // An old account's name can be an email, which this refusal never tells.
        _holders.Holders[RoleNames.Records] = ["clerk.one", "clerk.two", "old.clerk@police.example"];
        var held = await Assert.ThrowsAsync<RoleInUseException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Records, 0)));
        Assert.Equal(["User without a name", "clerk.one", "clerk.two"], held.Holders);
        Assert.Equal(3, held.HolderCount);
        Assert.Empty(held.Settings);

        // Supervisor takes over locks and Command prepares public outputs when the agency chose nothing.
        var takeover = await Assert.ThrowsAsync<RoleInUseException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Supervisor, 0)));
        Assert.Equal([ConfigurationKeys.LockTakeoverRoles], takeover.Settings);
        var preparer = await Assert.ThrowsAsync<RoleInUseException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Command, 0)));
        Assert.Equal([ConfigurationKeys.PublicOutputPreparerRoles], preparer.Settings);

        Assert.Null(await RowOrNullAsync(RoleNames.Records));
        Assert.Empty(await RoleMessagesAsync("Retired"));
    }

    [Fact]
    public async Task A_retired_role_a_setting_names_again_confers_neither_lock_takeover_nor_preparing_public_outputs()
    {
        // Retiring Supervisor and Command needs settings that name neither; reset to their defaults afterwards (no row), the
        // settings name them again. Someone who holds them (a standing role can be given while retired) gets nothing through
        // them until they are reinstated (round 2 of #714's review).
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.AddRange(
                new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.LockTakeoverRoles, RoleNames.Admin),
                new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.PublicOutputPreparerRoles, RoleNames.Admin));
            await db.SaveChangesAsync();
        }
        var supervisor = await Send(new RetireAgencyRoleCommand(RoleNames.Supervisor, 0));
        var command = await Send(new RetireAgencyRoleCommand(RoleNames.Command, 0));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.RemoveRange(await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA).ToListAsync());
            await db.SaveChangesAsync();
        }

        ActAs(RoleNames.Supervisor, AgencyA);
        Assert.False(await MayTakeOverAsync());
        ActAs(RoleNames.Command, AgencyA);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(RequirePreparerAsync);
        Assert.Contains("only retired ones", refused.Message);
        ActAs(RoleNames.Admin, AgencyA);
        Assert.True(await MayTakeOverAsync());

        // Reinstated (nobody the harness names holds them), they confer what the settings say again.
        await Send(new ReinstateAgencyRoleCommand(RoleNames.Supervisor, supervisor, false));
        await Send(new ReinstateAgencyRoleCommand(RoleNames.Command, command, false));
        ActAs(RoleNames.Supervisor, AgencyA);
        Assert.True(await MayTakeOverAsync());
        ActAs(RoleNames.Command, AgencyA);
        await RequirePreparerAsync();

        async Task<bool> MayTakeOverAsync()
        {
            using var scope = _provider.CreateScope();
            return await LockTakeoverRoles.IsPermittedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), AgencyA, CancellationToken.None);
        }

        async Task RequirePreparerAsync()
        {
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await PublicOutputAccess.RequirePreparerRoleAsync(db, scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), AgencyA,
                await ReportSettings.ReadAsync(db, AgencyA, CancellationToken.None), CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_holder_without_a_name_is_named_as_such_never_by_anything_else()
    {
        _holders.Holders[RoleNames.Analyst] = ["Zed Analyst", null];
        var held = await Assert.ThrowsAsync<RoleInUseException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Analyst, 0)));
        Assert.Equal([Modules.Records.Application.Organization.Queries.OrganizationDtos.UserWithoutName, "Zed Analyst"], held.Holders);
        Assert.Equal(2, held.HolderCount);
    }

    [Fact]
    public async Task A_retired_role_may_be_renamed_and_any_other_change_to_it_is_refused_as_retired_whatever_the_version()
    {
        var retired = await Send(new RetireAgencyRoleCommand(RoleNames.Analyst, 0));
        var renamed = await Send(new UpdateAgencyRoleCommand(RoleNames.Analyst, "Intelligence analyst", "Retired with the old unit", retired));
        var row = await RowAsync(RoleNames.Analyst);
        Assert.Equal(("Intelligence analyst", true, renamed), (row.DisplayName, row.IsRetired, row.Version));

        // Retired comes first: a stale version does not hide it (round 3 of #714's review).
        foreach (var version in new[] { 0L, renamed })
        {
            await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Analyst, version)));
            await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SetAgencyRoleGrantsCommand(RoleNames.Analyst,
                [new RoleGrantInput(Permissions.IncidentRead, "agency")], version, false)));
            await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new ResetAgencyRoleCommand(RoleNames.Analyst, version, false)));
        }
    }

    [Fact]
    public async Task Reinstating_a_role_nobody_holds_is_still_held_to_a_separation_rule_the_agency_enforces()
    {
        await Send(new Modules.Records.Application.Roles.Commands.AddPermissionConflict.AddPermissionConflictCommand(
            Permissions.IncidentApprove, Permissions.IncidentVoid, SeparationModes.Enforce));
        var sergeant = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Night sergeant", null, null,
            [Permissions.IncidentRead, Permissions.IncidentApprove, Permissions.IncidentVoid], null);
        sergeant.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, sergeant);

        var version = (await RowAsync(sergeant.RoleName)).Version;
        await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() =>
            Send(new ReinstateAgencyRoleCommand(sergeant.RoleName, version, true)));
        Assert.True((await RowAsync(sergeant.RoleName)).IsRetired);
        Assert.Empty(await RoleMessagesAsync("Reinstated"));
    }

    [Fact]
    public async Task A_role_nobody_holds_is_retired_grants_nothing_and_is_reinstated_without_a_grant_check()
    {
        var version = await Send(new RetireAgencyRoleCommand(RoleNames.Dispatcher, 0));
        Assert.DoesNotContain(RoleNames.Dispatcher, Roles().ActiveRoles(AgencyA));
        Assert.Empty(Roles().For(AgencyA, RoleNames.Dispatcher));
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new RetireAgencyRoleCommand(RoleNames.Dispatcher, version)));
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new CreateAgencyRoleCommand("Call taker", null, RoleNames.Dispatcher, null, false)));

        // Nobody holds it, so reinstating gives nobody anything: no D37 and no confirmation, even for what the editor lacks.
        var juvenile = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Youth detective", null, null,
            [Permissions.RestrictedJuvenile], null);
        juvenile.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, juvenile);
        await Send(new ReinstateAgencyRoleCommand(juvenile.RoleName, (await RowAsync(juvenile.RoleName)).Version, false));
        Assert.Contains(Permissions.RestrictedJuvenile, Roles().For(AgencyA, juvenile.RoleName));

        var dispatcher = await Send(new ReinstateAgencyRoleCommand(RoleNames.Dispatcher, version, false));
        Assert.Contains(RoleNames.Dispatcher, Roles().ActiveRoles(AgencyA));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ReinstateAgencyRoleCommand(RoleNames.Dispatcher, dispatcher, false)));

        Assert.Equal([$"Role Dispatcher retired: it grants nothing until reinstated."], await RoleMessagesAsync("Retired"));
        Assert.Equal(2, (await RoleMessagesAsync("Reinstated")).Count);
    }

    [Fact]
    public async Task Reinstating_a_role_someone_holds_is_a_grant_to_them_held_to_D37_and_the_confirmation()
    {
        var juvenile = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Youth detective", null, null,
            [Permissions.IncidentRead, Permissions.RestrictedJuvenile], null);
        juvenile.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, juvenile);
        _holders.Holders[juvenile.RoleName] = ["detective.one"];
        var version = (await RowAsync(juvenile.RoleName)).Version;

        var notHeld = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new ReinstateAgencyRoleCommand(juvenile.RoleName, version, true)));
        Assert.Contains(Permissions.RestrictedJuvenile, notHeld.Message);

        await AdminAlsoHoldsAsync(Permissions.RestrictedJuvenile);
        var unconfirmed = await Assert.ThrowsAsync<ConfirmationRequiredException>(() =>
            Send(new ReinstateAgencyRoleCommand(juvenile.RoleName, version, false)));
        Assert.Equal([Permissions.RestrictedJuvenile], unconfirmed.Permissions);
        Assert.True((await RowAsync(juvenile.RoleName)).IsRetired);

        await Send(new ReinstateAgencyRoleCommand(juvenile.RoleName, version, true));
        Assert.False((await RowAsync(juvenile.RoleName)).IsRetired);
        Assert.Equal([$"Role {juvenile.RoleName} (\"Youth detective\") reinstated (confirmed as restricted access or limited to units: restricted.juvenile)."],
            await RoleMessagesAsync("Reinstated"));
    }

    [Fact]
    public async Task A_custom_roles_reset_row_says_it_was_reset_to_its_default()
    {
        var made = await Send(new CreateAgencyRoleCommand("Second analyst", null, RoleNames.Analyst,
            [new RoleGrantInput(Permissions.IncidentRead, "agency")], false));
        await Send(new ResetAgencyRoleCommand(made.Role, made.Version, ConfirmRestrictedAccess: false));

        var row = await RowAsync(made.Role);
        Assert.True(RoleGrants.Stored(RoleGrants.Held(made.Role, row)).SetEquals(RoleGrants.StoredDefaults(RoleNames.Analyst)));
        Assert.StartsWith($"Role {made.Role} (\"Second analyst\") reset to the default (the Analyst default as it is now, which it does not follow): added ",
            (await RoleMessagesAsync("PermissionsChanged")).Single());
    }

    /// <summary>3.3 D18: one role alone opens a sealed record, so a copy of it goes back to the rest of its default.</summary>
    [Fact]
    public async Task A_copy_of_the_custodians_role_is_reset_without_what_that_role_alone_can_hold()
    {
        var custodians = RoleGrants.Held(RoleNames.CustodianOfRecords, null).Keys.ToList();
        Assert.Contains(Permissions.RestrictedSealed, custodians);
        var rest = custodians.Except([Permissions.RestrictedSealed]).ToArray();
        await AdminAlsoHoldsAsync(rest);
        // Copied as it is, it is refused with why, and not made with less than was asked for.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateAgencyRoleCommand("Court clerk", null, RoleNames.CustodianOfRecords, null, true)));
        Assert.Contains($"Only the Custodian of records role can hold {Permissions.RestrictedSealed}", refused.Message);
        var made = await Send(new CreateAgencyRoleCommand("Court clerk", null, RoleNames.CustodianOfRecords,
            [new RoleGrantInput(Permissions.IncidentRead, "agency")], true));

        await Send(new ResetAgencyRoleCommand(made.Role, made.Version, ConfirmRestrictedAccess: true));

        Assert.Equal(rest.Order(), RoleGrants.Held(made.Role, await RowAsync(made.Role)).Keys.Order());
    }

    private async Task AdminAlsoHoldsAsync(params string[] permissions)
    {
        var admin = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Admin);
        admin.SetPermissions([.. RoleGrants.StoredDefaults(RoleNames.Admin), .. permissions], RoleGrants.StoredDefaults(RoleNames.Admin).ToArray());
        admin.ClearDomainEvents();
        await StoreAsync(AgencyA, admin);
    }

    private async Task StoreAsync(Guid agencyId, params AgencyRole[] rows)
    {
        var previous = _actor.AgencyId;
        _actor.AgencyId = agencyId;
        await using (var db = CreateDb())
        {
            foreach (var row in rows)
                row.ClearDomainEvents();
            db.AgencyRoles.AddRange(rows);
            await db.SaveChangesAsync();
        }
        _actor.AgencyId = previous;
        Roles().Invalidate(agencyId);
    }

    private async Task<AgencyRole> RowAsync(string key) => (await RowOrNullAsync(key))!;

    private async Task<AgencyRole?> RowOrNullAsync(string key)
    {
        await using var db = CreateDb();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.AgencyId == AgencyA && r.RoleName == key);
    }

    private async Task<List<string>> RoleMessagesAsync(string action)
    {
        await using var db = CreateDb();
        return (await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RecordType == "Role" && a.ActionType == action)
                .Select(a => new { a.OccurredOnUtc, a.Message }).ToListAsync())
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToList();
    }

    private IAgencyRolePermissions Roles() => _provider.GetRequiredService<IAgencyRolePermissions>();

    private bool CurrentUserHas(string permission)
    {
        using var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ICurrentUserContext>().HasPermission(permission);
    }

    private void ActAs(string role, Guid agencyId)
    {
        _actor.Role = role;
        _actor.AgencyId = agencyId;
    }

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
        public string Role { get; set; } = RoleNames.Admin;

        /// <summary>Whether the role is held only until a date (roadmap 1.3R PR 5b).</summary>
        public bool UntilADate { get; set; }
        public Guid AgencyId { get; set; } = AgencyA;
        public Guid UserId { get; } = Guid.NewGuid();
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class AgencyRoleUser(Actor actor, IAgencyRolePermissions roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == actor.Role;
        public bool HoldsRoleForGood(string roleName) => IsInRole(roleName) && !actor.UntilADate;
        public bool HasPermission(string permission) => roles.IsGranted(actor.AgencyId, actor.UserId, permission, IsInRole);
        public bool IsDemoUser => false;
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    /// <summary>The accounts of the harness: who holds which role in agency A, by user name.</summary>
    private sealed class HoldersRoleStore : IUserRoleStore
    {
        public Dictionary<string, List<string?>> Holders { get; } = new(StringComparer.Ordinal);

        public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<UserRoleAccount?>(null);

        public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);

        public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

        public Task<IReadOnlyList<RoleHolder>> GetRoleHoldersAsync(
            Guid agencyId, string role, DateOnly from, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RoleHolder>>(agencyId == AgencyA && Holders.TryGetValue(role, out var names)
                ? names.Select(n => new RoleHolder(Guid.NewGuid(), n)).ToList()
                : []);

        public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
            Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This harness gives no roles.");
    }

    [Fact]
    public async Task Giving_a_retired_role_is_checked_against_the_grants_it_keeps()
    {
        // A retired role grants nothing, but it grants again when reinstated: giving it is weighed by what it keeps (R5), so
        // nobody gives it past D37 or the restricted-access rule for a later reinstatement to hand over.
        var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
        officer.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        var juvenile = AgencyRole.CreateCustom(JurisdictionId, AgencyA, "custom-abcdef123456", "Youth detective", null, null,
            [Permissions.IncidentRead, Permissions.RestrictedJuvenile], null);
        juvenile.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        await StoreAsync(AgencyA, officer, juvenile);
        var roles = Roles();
        Assert.Empty(roles.GrantsFor(AgencyA, RoleNames.Officer));
        Assert.Equal(RoleGrants.Defaults(RoleNames.Officer), roles.KeptGrantsFor(AgencyA, RoleNames.Officer));

        var dispatcher = new UserRoleAccount(Guid.NewGuid(), JurisdictionId, AgencyA, IsActive: true, [RoleNames.Dispatcher], [AgencyA]);
        static RoleDays Days(Guid agency) => new(new DateOnly(2026, 12, 14), null);
        var refused = UserRoleAssignmentRule.Refusal(roles, new AgencyDays(), dispatcher, new HashSet<Guid> { AgencyA }, [(RoleNames.Officer, AgencyA)], Days);
        Assert.NotNull(refused);
        Assert.Contains($"The {RoleNames.Officer} role grants permissions you don't hold", refused);
        Assert.Equal([Permissions.RestrictedJuvenile],
            UserRoleAssignmentRule.RestrictedAccessGiven(roles, dispatcher, [(juvenile.RoleName, AgencyA)], Days));
        // A refusal or a warning names a role of the agency's own as people know it, never by its key.
        Assert.Equal("Youth detective", UserRoleAssignmentRule.Named(roles, AgencyA, juvenile.RoleName));
        Assert.Equal(RoleNames.Officer, UserRoleAssignmentRule.Named(roles, AgencyA, RoleNames.Officer));
    }

    [Fact]
    public async Task A_new_role_refused_by_a_separation_rule_is_named_as_asked_and_not_made()
    {
        await Send(new Modules.Records.Application.Roles.Commands.AddPermissionConflict.AddPermissionConflictCommand(
            Permissions.IncidentApprove, Permissions.IncidentVoid, SeparationModes.Enforce));

        var refused = await Assert.ThrowsAsync<SeparationOfDutiesRefusedException>(() => Send(new CreateAgencyRoleCommand("Night sergeant", null, null,
            [new(Permissions.IncidentRead, "agency"), new(Permissions.IncidentApprove, "agency"), new(Permissions.IncidentVoid, "agency")], false)));
        Assert.Contains("the Night sergeant role can't hold", refused.Message);
        Assert.DoesNotContain(AgencyRoleNames.CustomPrefix, refused.Message);
        Assert.Empty(await RoleMessagesAsync("Created"));
    }
}
