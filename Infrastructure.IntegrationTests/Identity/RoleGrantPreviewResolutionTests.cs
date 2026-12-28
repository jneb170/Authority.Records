using FluentValidation;
using Infrastructure.IntegrationTests.Organization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Application.Roles.Queries.PreviewRoleGrants;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3R, R7: the preview of a role is what the server enforces. For every permission and scope a role may hold it at, a
/// preview line says "held" if and only if <see cref="IAgencyRolePermissions"/> grants the permission to somebody who holds that role
/// alone: with what it requires and without, with its module switched off, limited to units (for somebody in them), and with the
/// role retired. Unsaved grants read as the same role saved.
/// </summary>
public sealed class RoleGrantPreviewResolutionTests : OrganizationHarness
{
    private const string Key = "custom-preview00001";

    private readonly Guid _member = Guid.NewGuid();
    private readonly Guid _outsider = Guid.NewGuid();

    /// <summary>Every agency permission at each scope it takes: the nth list holds each at its nth scope, or its widest.</summary>
    private static IEnumerable<Dictionary<string, PermissionScope>> EveryPermissionAtEveryScope()
        => Enumerable.Range(0, PermissionScopes.All.Count).Select(n => Permissions.Agency.ToDictionary(
            p => p,
            p => PermissionScopes.AllowedFor(p) is var allowed ? allowed[Math.Min(n, allowed.Count - 1)] : default,
            StringComparer.Ordinal));

    [Fact]
    public async Task Every_permission_at_every_scope_is_held_in_the_preview_exactly_when_it_is_granted()
    {
        foreach (var grants in EveryPermissionAtEveryScope())
        {
            await StoreAsync(grants);
            var lines = await AgreesAsync(_outsider);
            // Every permission is there, at its scope; the one another role alone can hold is dropped from a stored role.
            Assert.Equal(
                grants.Where(g => RolePermissions.CanHold(Key, g.Key)).Select(g => $"{g.Key}@{PermissionScopes.NameOf(g.Value)}").Order(),
                lines.Select(l => $"{l.Permission}@{l.Scope}").Order());
        }
    }

    [Fact]
    public async Task Each_permission_alone_is_held_in_the_preview_exactly_when_it_is_granted_alone()
    {
        // Alone, a permission that requires another is not held (D34).
        foreach (var permission in Permissions.Agency.Where(p => RolePermissions.CanHold(Key, p)))
        {
            await StoreAsync(new Dictionary<string, PermissionScope> { [permission] = PermissionScopes.AllowedFor(permission)[0] });
            var line = Assert.Single(await AgreesAsync(_outsider));
            Assert.Equal(PermissionCatalog.Requires(permission).Count > 0, line.NotHeldBecause is not null);
            if (line.NotHeldBecause is { } because)
                Assert.All(PermissionCatalog.Requires(permission), required => Assert.Contains(required, because));
        }
    }

    [Fact]
    public async Task A_module_switched_off_takes_its_permissions_and_those_of_the_modules_that_need_it()
    {
        await StoreAsync(EveryPermissionAtEveryScope().Last());
        foreach (var module in ModuleCatalog.All.Where(m => m.Switchable))
        {
            await SwitchAsync(module.Key, on: false);
            var preview = await PreviewAsync();
            await AgreesAsync(_outsider);

            var off = preview.Modules.Where(m => m.State == PreviewModuleStates.Off).Select(m => m.Module);
            Assert.Equal(ModuleCatalog.DependantsOf(module.Key).Append(module.Key).Order(), off.Order());
            Assert.All(preview.Modules.Where(m => m.State == PreviewModuleStates.Off), m =>
            {
                Assert.Contains("switched off for this agency", m.Note);
                Assert.All(m.Lines, l => Assert.Equal(m.Note, l.NotHeldBecause));
            });
            await SwitchAsync(module.Key, on: true);
        }
    }

    [Fact]
    public async Task A_module_limited_to_units_is_held_by_their_people_alone_and_the_preview_names_the_units()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var squad = await CreateUnitAsync("Squad A", patrol);
        Directory.Add(_member, AgencyA, "Mia Member", RoleNames.Officer);
        await AssignAsync(_member, squad, Today.AddDays(-1));
        await StoreAsync(EveryPermissionAtEveryScope().Last());

        foreach (var module in ModuleCatalog.All.Where(m => m.Switchable))
        {
            await LimitAsync(module.Key, patrol);
            var preview = await PreviewAsync();
            await AgreesAsync(_member);

            var limited = preview.Modules.Where(m => m.State == PreviewModuleStates.Limited).ToList();
            Assert.Equal(ModuleCatalog.DependantsOf(module.Key).Append(module.Key).Order(), limited.Select(m => m.Module).Order());
            foreach (var of in limited)
            {
                var limit = Assert.Single(of.Limits);
                Assert.Equal((module.Key, "Patrol"), (limit.Module, Assert.Single(limit.Units).Name));
                Assert.Contains("limited to Patrol: only people assigned there", of.Note);
                // Somebody outside the units holds none of it, which the note says and the line does not deny.
                Assert.All(of.Lines, l => Assert.False(Granted(_outsider, l.Permission)));
            }
            await LimitAsync(module.Key);
        }
    }

    [Fact]
    public async Task A_retired_role_keeps_its_lines_and_grants_none_of_them()
    {
        await StoreAsync(EveryPermissionAtEveryScope().Last(), retired: true);

        var lines = await AgreesAsync(_outsider);
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Equal("The role is retired: it grants nothing until it is reinstated.", l.NotHeldBecause));
        Assert.True((await PreviewAsync()).IsRetired);
    }

    [Fact]
    public async Task Every_default_role_previews_as_it_is_granted()
    {
        // Agency B follows the defaults and agency A's older roles are on their legacy basis: no row, and a row with no list.
        foreach (var (admin, agency) in new[] { (AdminB, AgencyB), (AdminA, AgencyA) })
        {
            ActAs(admin, agency, RoleNames.Admin);
            foreach (var role in RoleNames.Agency)
            {
                var preview = await Send(new PreviewRoleGrantsQuery(role, null));
                Assert.Equal((role, false), (preview.Role, preview.IsRetired));
                var held = preview.Modules.SelectMany(m => m.Lines).Where(l => l.NotHeldBecause is null).Select(l => l.Permission);
                Assert.Equal(Permissions.Agency.Where(p => Roles(r => r.IsGranted(agency, _outsider, p, x => x == role))).Order(), held.Order());
            }
        }
    }

    [Fact]
    public async Task Grants_not_saved_yet_read_as_the_same_role_saved()
    {
        AsAdminA();
        foreach (var grants in EveryPermissionAtEveryScope())
        {
            var given = grants.Where(g => RolePermissions.CanHold(Key, g.Key)).ToDictionary(g => g.Key, g => g.Value);
            await StoreAsync(given);
            var saved = await PreviewAsync();
            var unsaved = await Send(new PreviewRoleGrantsQuery(null, Inputs(given)));

            Assert.Null(unsaved.Role);
            Assert.Equal(saved.Modules.SelectMany(m => m.Lines), unsaved.Modules.SelectMany(m => m.Lines));
            Assert.Equal(saved.Restricted, unsaved.Restricted);
            Assert.Equal(saved.CannotGrant, unsaved.CannotGrant);
        }
        Assert.Empty((await Send(new PreviewRoleGrantsQuery(null, []))).Modules);
    }

    [Fact]
    public async Task What_the_editor_could_not_save_is_what_the_save_refuses()
    {
        // The administrator holds no restricted access (D27), and this one reads incidents at unit scope.
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await SetRolePermissionsAsync(AgencyB, RoleNames.Admin,
            [.. RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.IncidentRead), "incident.read@unit"]);
        var role = (await Send(new Modules.Records.Application.Roles.Queries.GetAgencyRoles.GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Dispatcher);
        List<RoleGrantInput> grants = [.. role.Grants.Select(g => new RoleGrantInput(g.Permission, g.Scope)),
            new(Permissions.IncidentRead, "agency"), new(Permissions.ReleasePrepare, "agency"), new(Permissions.ArrestRead, "agency")];

        var preview = await Send(new PreviewRoleGrantsQuery(RoleNames.Dispatcher, grants));

        Assert.Equal([new(Permissions.IncidentRead, "agency", "unit"), new PreviewCannotGrantDto(Permissions.ReleasePrepare, "agency", null)], preview.CannotGrant);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetAgencyRoleGrantsCommand(RoleNames.Dispatcher, grants, role.Version, true)));
        Assert.EndsWith("You don't hold: incident.read at agency scope (you hold it at unit), release.prepare.", refused.Message);

        // What the role holds already is no grant, though the editor does not hold it: a set that leaves it in place saves.
        var clerk = await Send(new PreviewRoleGrantsQuery(RoleNames.Records, Inputs(RoleGrants.Defaults(RoleNames.Records))));
        Assert.Empty(clerk.CannotGrant);
        // The role as it is saved says what the editor could not give to another role.
        Assert.Contains((await Send(new PreviewRoleGrantsQuery(RoleNames.Records, null))).CannotGrant, g => g.Permission == Permissions.ReleasePrepare);
    }

    [Fact]
    public async Task Scopes_requirements_conflicts_and_the_law_read_as_the_agency_is_set()
    {
        AsAdminA();
        RoleGrantInput[] grants =
        [
            new(Permissions.IncidentWrite, "unit"), new(Permissions.CaseRead, "agency"), new(Permissions.RestrictedJuvenile, "division"),
            new(Permissions.AdminUsers, "agency"),
        ];
        var preview = await Send(new PreviewRoleGrantsQuery(null, grants));

        Assert.Equal(OrganizationScopes.AgencyWide, preview.OrganizationScope);
        Assert.Equal("the whole agency, until the agency organizes access by unit", LineOf(preview, Permissions.IncidentWrite).ScopeText);
        // A list still being edited is previewed with what it lacks, where a save refuses it.
        var needs = Assert.Single(preview.RequirementsMissing);
        Assert.Equal((Permissions.IncidentWrite, Permissions.IncidentRead), (needs.Permission, Assert.Single(needs.Needs)));
        Assert.Contains("reaches no case", LineOf(preview, Permissions.CaseRead).Note);
        Assert.Null(LineOf(preview, Permissions.CaseRead).NotHeldBecause);
        var conflict = Assert.Single(preview.Separation);
        Assert.Equal((SeparationRules.UserAdminRestricted, SeparationModes.Warn), (conflict.Rule, conflict.Mode));
        Assert.Contains("admin.users together with restricted.juvenile", conflict.Text);
        Assert.Contains("Family Code 58.008(b)(2)", Assert.Single(preview.Restricted).Text);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        preview = await Send(new PreviewRoleGrantsQuery(null, grants));

        Assert.Equal(OrganizationScopes.Units, preview.OrganizationScope);
        Assert.Equal("reports of their unit and the units under it, those no unit owns, and those they wrote, are the reporting officer of, or are assigned to",
            LineOf(preview, Permissions.IncidentWrite).ScopeText);
        // An agency outside Texas never has a Texas statute cited to it.
        Assert.DoesNotContain("Family Code", Assert.Single(preview.Restricted).Text);
    }

    [Fact]
    public async Task What_is_not_a_role_or_a_grant_is_refused_and_only_a_role_editor_asks()
    {
        AsAdminA();
        await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewRoleGrantsQuery(null, null)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewRoleGrantsQuery(RoleNames.Super, null)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewRoleGrantsQuery(null, [new("super.jurisdictions", "agency")])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewRoleGrantsQuery(null, [new(Permissions.NameRead, "own")])));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PreviewRoleGrantsQuery("custom-zzzzzzzzzzzz", null)));
        Assert.Equal("Role not found.", missing.Message);

        // Another agency's role is not there to be read.
        await StoreAsync(new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Agency });
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PreviewRoleGrantsQuery(Key, null)));

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PreviewRoleGrantsQuery(RoleNames.Officer, null)));
    }

    /// <summary>Holds the stored role's preview to the resolution for <paramref name="user"/>, line by line, and returns the lines.</summary>
    private async Task<IReadOnlyList<PreviewLineDto>> AgreesAsync(Guid user)
    {
        var lines = (await PreviewAsync()).Modules.SelectMany(m => m.Lines).ToList();
        foreach (var line in lines)
            Assert.True(Granted(user, line.Permission) == line.NotHeldBecause is null,
                $"{line.Permission}@{line.Scope}: granted is {Granted(user, line.Permission)}, the preview says {line.NotHeldBecause ?? "held"}");
        // And nothing is granted that the preview leaves out.
        Assert.All(Permissions.Agency.Except(lines.Select(l => l.Permission)), p => Assert.False(Granted(user, p), p));
        return lines;
    }

    private bool Granted(Guid user, string permission) => Roles(r => r.IsGranted(AgencyA, user, permission, role => role == Key));

    private async Task<RoleGrantPreviewDto> PreviewAsync()
    {
        AsAdminA();
        return await Send(new PreviewRoleGrantsQuery(Key, null));
    }

    private static PreviewLineDto LineOf(RoleGrantPreviewDto preview, string permission)
        => preview.Modules.SelectMany(m => m.Lines).Single(l => l.Permission == permission);

    private static List<RoleGrantInput> Inputs(IReadOnlyDictionary<string, PermissionScope> grants)
        => grants.Select(g => new RoleGrantInput(g.Key, PermissionScopes.NameOf(g.Value))).ToList();

    /// <summary>Makes the agency's role hold exactly <paramref name="grants"/>, whatever they lack or may not be held by it.</summary>
    private async Task StoreAsync(IReadOnlyDictionary<string, PermissionScope> grants, bool retired = false)
    {
        AsAdminA();
        await using (var db = CreateDb())
        {
            await db.AgencyRoles.IgnoreQueryFilters().Where(r => r.AgencyId == AgencyA && r.RoleName == Key).ExecuteDeleteAsync();
            var role = AgencyRole.CreateCustom(JurisdictionId, AgencyA, Key, "Previewed", null, null, RoleGrants.Stored(grants), null);
            if (retired)
                role.Retire(DateTime.UnixEpoch);
            role.ClearDomainEvents();
            db.AgencyRoles.Add(role);
            await db.SaveChangesAsync();
        }
        ForgetRoles(AgencyA);
    }

    private async Task<long> VersionOfAsync(string module)
        => (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == module).Version;

    private async Task SwitchAsync(string module, bool on)
    {
        AsAdminA();
        await Send(new SetAgencyModuleCommand(module, on, await VersionOfAsync(module), ConfirmRestrictedAccess: true));
    }

    private async Task LimitAsync(string module, params Guid[] units)
    {
        AsAdminA();
        await Send(new SetAgencyModuleUnitsCommand(module, Limited: units.Length > 0, units, await VersionOfAsync(module), ConfirmRestrictedAccess: true));
    }
}
