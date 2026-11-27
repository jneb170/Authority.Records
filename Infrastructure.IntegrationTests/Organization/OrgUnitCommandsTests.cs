using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3: the unit commands through the real pipeline and database. The tree is stored with a materialised path
/// that a move rewrites for the whole subtree; names are unique among active siblings and codes among the agency's
/// active units; deactivation and reactivation follow the tree and the assignments; every change is audited.
/// </summary>
public sealed class OrgUnitCommandsTests : OrganizationHarness
{
    [Fact]
    public async Task Units_are_listed_as_a_tree_parents_before_children_siblings_by_name()
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var squadB = await CreateUnitAsync("Squad B", patrol);
        var squadA = await CreateUnitAsync("Squad A", patrol);
        var team = await CreateUnitAsync("Team 1", squadB);
        var investigations = await CreateUnitAsync("Investigations");

        // Reading the structure needs config.read only: pickers use it.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var units = await Send(new GetOrgUnitsQuery());

        Assert.Equal([investigations, patrol, squadA, squadB, team], units.Select(u => u.Id));
        Assert.Equal([0, 0, 1, 1, 2], units.Select(u => u.Depth));
        Assert.Equal([null, null, patrol, patrol, squadB], units.Select(u => u.ParentId));
        Assert.Equal(OrgUnitKind.Division, units.Single(u => u.Id == patrol).Kind);

        await using var db = CreateDb();
        var stored = await db.OrgUnits.AsNoTracking().SingleAsync(u => u.Id == team);
        Assert.Equal(OrgUnit.Segment(patrol) + OrgUnit.Segment(squadB) + OrgUnit.Segment(team), stored.Path);
    }

    [Fact]
    public async Task Inactive_units_are_listed_only_when_asked()
    {
        var active = await CreateUnitAsync("Patrol");
        var retired = await CreateUnitAsync("Vice");
        await Send(new DeactivateOrgUnitCommand(retired));

        Assert.Equal([active], (await Send(new GetOrgUnitsQuery())).Select(u => u.Id));
        var all = await Send(new GetOrgUnitsQuery(IncludeInactive: true));
        Assert.Equal([active, retired], all.Select(u => u.Id));
        Assert.False(all.Single(u => u.Id == retired).IsActive);
    }

    [Fact]
    public async Task A_name_is_unique_among_the_active_units_under_the_same_parent_only()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var investigations = await CreateUnitAsync("Investigations");
        var squad = await CreateUnitAsync("Squad A", patrol);

        var taken = await Assert.ThrowsAsync<DomainException>(() => CreateUnitAsync(" squad a ", patrol));
        Assert.Equal("unit.name-taken", taken.Code);

        // The same name elsewhere in the tree, or at the top, is another unit.
        await CreateUnitAsync("Squad A", investigations);
        await CreateUnitAsync("Squad A");

        // A top-level name clashes with top-level units only.
        Assert.Equal("unit.name-taken", (await Assert.ThrowsAsync<DomainException>(() => CreateUnitAsync("PATROL"))).Code);

        // Once the first is inactive, its name is free; reactivating it is then refused.
        await Send(new DeactivateOrgUnitCommand(squad));
        await CreateUnitAsync("Squad A", patrol);
        Assert.Equal("unit.name-taken", (await Assert.ThrowsAsync<DomainException>(() => Send(new ReactivateOrgUnitCommand(squad)))).Code);
        Assert.False((await UnitAsync(squad)).IsActive);
    }

    [Fact]
    public async Task Renaming_onto_a_siblings_name_is_refused_and_keeping_its_own_name_is_not()
    {
        var patrol = await CreateUnitAsync("Patrol");
        await CreateUnitAsync("Squad A", patrol);
        var squadB = await CreateUnitAsync("Squad B", patrol);
        var version = (await UnitAsync(squadB)).Version;

        Assert.Equal("unit.name-taken", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateOrgUnitCommand(squadB, "Squad A", null, OrgUnitKind.Unit, null, patrol, version)))).Code);

        var next = await Send(new UpdateOrgUnitCommand(squadB, "Squad B", "SQB", OrgUnitKind.Unit, "Squad", patrol, version));
        Assert.True(next > version);
        var updated = await UnitAsync(squadB);
        Assert.Equal(("Squad B", "SQB", "Squad", next), (updated.Name, updated.Code, updated.TypeLabel, updated.Version));
    }

    [Fact]
    public async Task A_code_is_unique_among_the_agencys_active_units()
    {
        var patrol = await CreateUnitAsync("Patrol", code: "PD");
        var investigations = await CreateUnitAsync("Investigations");

        Assert.Equal("unit.code-taken", (await Assert.ThrowsAsync<DomainException>(() =>
            CreateUnitAsync("Traffic", investigations, code: " pd "))).Code);

        // Units without a code never clash, and another agency has its own codes.
        await CreateUnitAsync("Traffic", investigations);
        await CreateUnitAsync("Records");
        await CreateUnitAsync("Patrol", code: "PD", agencyId: AgencyB);

        // An inactive unit's code is free again, and reactivating the old unit is then refused.
        await Send(new DeactivateOrgUnitCommand(patrol));
        await CreateUnitAsync("Patrol Bureau", code: "PD");
        Assert.Equal("unit.code-taken", (await Assert.ThrowsAsync<DomainException>(() => Send(new ReactivateOrgUnitCommand(patrol)))).Code);
    }

    [Fact]
    public async Task A_move_also_rewrites_the_path_of_inactive_units_beneath()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var investigations = await CreateUnitAsync("Investigations");
        var retired = await CreateUnitAsync("Old squad", patrol);
        await Send(new DeactivateOrgUnitCommand(retired));

        await Send(new UpdateOrgUnitCommand(patrol, "Patrol", null, OrgUnitKind.Unit, null, investigations, (await UnitAsync(patrol)).Version));

        await using var db = CreateDb();
        var stored = await db.OrgUnits.AsNoTracking().SingleAsync(u => u.Id == retired);
        Assert.Equal(OrgUnit.Segment(investigations) + OrgUnit.Segment(patrol) + OrgUnit.Segment(retired), stored.Path);
        Assert.Equal(2, (await UnitAsync(retired)).Depth);
    }

    [Fact]
    public async Task A_move_that_would_make_the_tree_too_deep_is_refused_and_saves_nothing()
    {
        var maxDepth = OrgUnit.PathMaxLength / OrgUnit.Segment(Guid.Empty).Length;
        Guid? deepest = null;
        for (var depth = 1; depth < maxDepth; depth++)
            deepest = await CreateUnitAsync($"Level {depth}", deepest);
        var moving = await CreateUnitAsync("Moving");
        var beneath = await CreateUnitAsync("Beneath", moving);

        var version = (await UnitAsync(moving)).Version;
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateOrgUnitCommand(moving, "Moving", null, OrgUnitKind.Unit, null, deepest, version)));
        Assert.Equal("unit.depth", refused.Code);

        await using var db = CreateDb();
        Assert.True(await db.OrgUnits.AllAsync(u => u.Path.Length <= OrgUnit.PathMaxLength));
        Assert.Null((await UnitAsync(moving)).ParentId);
        Assert.Equal(1, (await UnitAsync(beneath)).Depth);
    }

    [Fact]
    public async Task A_move_rewrites_the_stored_path_of_every_unit_beneath_and_is_audited()
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var squad = await CreateUnitAsync("Squad A", patrol);
        var team = await CreateUnitAsync("Team 1", squad);
        var crew = await CreateUnitAsync("Crew", team);
        var bystander = await CreateUnitAsync("Squad B", patrol);
        var version = (await UnitAsync(squad)).Version;

        await Send(new UpdateOrgUnitCommand(squad, "Squad A", null, OrgUnitKind.Unit, null, investigations, version));

        await using var db = CreateDb();
        var paths = await db.OrgUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Path);
        var root = OrgUnit.Segment(investigations) + OrgUnit.Segment(squad);
        Assert.Equal(root, paths[squad]);
        Assert.Equal(root + OrgUnit.Segment(team), paths[team]);
        Assert.Equal(root + OrgUnit.Segment(team) + OrgUnit.Segment(crew), paths[crew]);
        Assert.Equal(OrgUnit.Segment(patrol) + OrgUnit.Segment(bystander), paths[bystander]);

        var depths = (await Send(new GetOrgUnitsQuery())).ToDictionary(u => u.Id, u => u.Depth);
        Assert.Equal((1, 2, 3), (depths[squad], depths[team], depths[crew]));

        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Unit" && a.ActionType == OrgUnitChanges.Moved).SingleAsync();
        Assert.Equal(squad, audit.AggregateId);
        Assert.Equal("Unit moved: Squad A moved under Investigations, from under Patrol.", audit.Message);
        Assert.Equal(AgencyA, audit.AgencyId);
    }

    [Fact]
    public async Task A_move_of_a_unit_from_the_top_says_where_it_came_from()
    {
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var records = await CreateUnitAsync("Records");

        await Send(new UpdateOrgUnitCommand(records, "Records", null, OrgUnitKind.Unit, null, investigations, (await UnitAsync(records)).Version));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Unit" && a.ActionType == OrgUnitChanges.Moved).SingleAsync();
        Assert.Equal("Unit moved: Records moved under Investigations, from the top of the structure.", audit.Message);
    }

    [Fact]
    public async Task An_administrator_moves_units_within_the_tree_they_work_in_but_not_a_unit_into_it()
    {
        // One top-level unit and no divisions: its whole subtree is the division of everyone in it (D27, DivisionOf).
        var department = await CreateUnitAsync("Department");
        var administration = await CreateUnitAsync("Administration", department);
        var patrol = await CreateUnitAsync("Patrol", department);
        var traffic = await CreateUnitAsync("Traffic", department);
        var squad = await CreateUnitAsync("Squad B", patrol);
        var reserve = await CreateUnitAsync("Reserve");
        await AssignAsync(OfficerA, administration, Today.AddDays(-10));

        // Within the department, nobody in Administration newly reaches Squad B, so OfficerA may move it.
        var squadUnit = await UnitAsync(squad);
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        await Send(new UpdateOrgUnitCommand(squad, squadUnit.Name, squadUnit.Code, squadUnit.Kind, squadUnit.TypeLabel, traffic, squadUnit.Version));
        Assert.Equal(traffic, (await UnitAsync(squad)).ParentId);

        // Into the department, Reserve would come within the division scope of everyone there, OfficerA included.
        var reserveUnit = await UnitAsync(reserve);
        ActAs(OfficerA, AgencyA, RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateOrgUnitCommand(
            reserve, reserveUnit.Name, reserveUnit.Code, reserveUnit.Kind, reserveUnit.TypeLabel, traffic, reserveUnit.Version)));
        Assert.Null((await UnitAsync(reserve)).ParentId);
    }

    [Fact]
    public async Task A_unit_cannot_be_moved_under_itself_or_beneath_itself()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var squad = await CreateUnitAsync("Squad A", patrol);
        var team = await CreateUnitAsync("Team 1", squad);
        var version = (await UnitAsync(patrol)).Version;

        Assert.Equal("unit.cycle", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateOrgUnitCommand(patrol, "Patrol", null, OrgUnitKind.Unit, null, team, version)))).Code);
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new UpdateOrgUnitCommand(patrol, "Patrol", null, OrgUnitKind.Unit, null, patrol, version)));

        Assert.Null((await UnitAsync(patrol)).ParentId);
        Assert.Equal(version, (await UnitAsync(patrol)).Version);
    }

    [Fact]
    public async Task A_unit_cannot_be_created_or_moved_under_an_inactive_unit()
    {
        var retired = await CreateUnitAsync("Retired");
        var squad = await CreateUnitAsync("Squad A");
        await Send(new DeactivateOrgUnitCommand(retired));

        Assert.Equal("unit.parent-inactive", (await Assert.ThrowsAsync<DomainException>(() => CreateUnitAsync("New", retired))).Code);
        var version = (await UnitAsync(squad)).Version;
        Assert.Equal("unit.parent-inactive", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateOrgUnitCommand(squad, "Squad A", null, OrgUnitKind.Unit, null, retired, version)))).Code);
    }

    [Fact]
    public async Task Another_agencys_units_are_not_found_and_not_listed()
    {
        var theirs = await CreateUnitAsync("Their patrol", agencyId: AgencyB);
        var ours = await CreateUnitAsync("Patrol");

        var asParent = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateUnitAsync("Squad", theirs));
        Assert.Equal("Unit record not found.", asParent.Message);
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateOrgUnitCommand(theirs, "Mine now", null, OrgUnitKind.Unit, null, null, 0)))).Message);
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new DeactivateOrgUnitCommand(theirs)))).Message);

        ActAs(AdminB, AgencyB, RoleNames.Admin);
        Assert.Equal([theirs], (await Send(new GetOrgUnitsQuery(IncludeInactive: true))).Select(u => u.Id));
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetUnitMembersQuery(ours)))).Message);
    }

    [Fact]
    public async Task A_stale_version_is_refused()
    {
        var unit = await CreateUnitAsync("Patrol");
        var version = (await UnitAsync(unit)).Version;
        await Send(new UpdateOrgUnitCommand(unit, "Patrol Bureau", null, OrgUnitKind.Division, null, null, version));

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateOrgUnitCommand(unit, "Patrol Division", null, OrgUnitKind.Division, null, null, version)));
        Assert.Contains("Someone else changed this unit", stale.Message);
        Assert.Equal("Patrol Bureau", (await UnitAsync(unit)).Name);
    }

    [Fact]
    public async Task Deactivation_waits_for_the_units_beneath_and_for_current_and_future_assignments()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var squad = await CreateUnitAsync("Squad A", patrol);
        var assignment = await AssignAsync(OfficerA, squad, Today.AddDays(-30));
        var future = await AssignAsync(OfficerA2, squad, Today.AddDays(10), kind: AssignmentKind.Temporary);
        await AssignAsync(OfficerA3, squad, Today.AddDays(-60), Today.AddDays(-31)); // ended long ago: history only

        Assert.Equal("unit.active-children", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateOrgUnitCommand(patrol)))).Code);
        Assert.Equal("unit.assigned", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateOrgUnitCommand(squad)))).Code);

        await Send(new EndAssignmentCommand(assignment, Today.AddDays(-1)));
        Assert.Equal("unit.assigned", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateOrgUnitCommand(squad)))).Code);

        await Send(new CancelAssignmentCommand(future));
        await Send(new DeactivateOrgUnitCommand(squad));
        await Send(new DeactivateOrgUnitCommand(patrol));

        Assert.False((await UnitAsync(squad)).IsActive);
        Assert.False((await UnitAsync(patrol)).IsActive);
    }

    [Fact]
    public async Task An_assignment_ending_today_still_holds_the_unit()
    {
        var squad = await CreateUnitAsync("Squad A");
        var assignment = await AssignAsync(OfficerA, squad, Today.AddDays(-30));
        await Send(new EndAssignmentCommand(assignment, Today));

        Assert.Equal("unit.assigned", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateOrgUnitCommand(squad)))).Code);
    }

    [Fact]
    public async Task Reactivation_waits_for_the_unit_above()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var squad = await CreateUnitAsync("Squad A", patrol);
        await Send(new DeactivateOrgUnitCommand(squad));
        await Send(new DeactivateOrgUnitCommand(patrol));

        Assert.Equal("unit.parent-inactive", (await Assert.ThrowsAsync<DomainException>(() => Send(new ReactivateOrgUnitCommand(squad)))).Code);

        await Send(new ReactivateOrgUnitCommand(patrol));
        await Send(new ReactivateOrgUnitCommand(squad));
        Assert.True((await UnitAsync(squad)).IsActive);
    }

    [Fact]
    public async Task Every_change_is_audited_in_the_agency()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var other = await CreateUnitAsync("Investigations");
        await Send(new UpdateOrgUnitCommand(patrol, "Patrol Bureau", "PB", OrgUnitKind.Division, null, null, (await UnitAsync(patrol)).Version));
        await Send(new UpdateOrgUnitCommand(patrol, "Patrol Bureau", "PB", OrgUnitKind.Division, null, other, (await UnitAsync(patrol)).Version));
        await Send(new DeactivateOrgUnitCommand(patrol));
        await Send(new ReactivateOrgUnitCommand(patrol));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.RecordType == "Unit" && a.AggregateId == patrol)
            .OrderBy(a => a.OccurredOnUtc)
            .ToListAsync();
        Assert.Equal([OrgUnitChanges.Created, OrgUnitChanges.Updated, OrgUnitChanges.Moved, OrgUnitChanges.Deactivated, OrgUnitChanges.Reactivated],
            rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal(AgencyA, r.AgencyId));
        Assert.All(rows, r => Assert.Equal(AdminA, r.UserId));
        Assert.Equal("Unit created: Patrol.", rows[0].Message);
    }

    [Fact]
    public async Task Only_admin_org_holders_change_the_structure()
    {
        var unit = await CreateUnitAsync("Patrol");

        foreach (var role in new[] { RoleNames.Supervisor, RoleNames.Officer, RoleNames.Command })
        {
            ActAs(SupervisorA, AgencyA, role);
            Assert.False(CurrentUserHas(Permissions.AdminOrg));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CreateOrgUnitCommand("Vice", null, OrgUnitKind.Unit, null, null)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateOrgUnitCommand(unit, "Mine", null, OrgUnitKind.Unit, null, null, 0)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeactivateOrgUnitCommand(unit)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReactivateOrgUnitCommand(unit)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SeedDefaultOrgUnitsCommand()));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetUnitMembersQuery(unit)));

            // Everyone who can read the agency's settings sees the units.
            Assert.Single(await Send(new GetOrgUnitsQuery()));
        }
    }

    [Theory]
    [InlineData(OrganizationScopes.AgencyWide, true)]
    [InlineData(OrganizationScopes.Units, true)]
    [InlineData(" Units ", true)]
    [InlineData("units", false)]
    [InlineData("Division", false)]
    [InlineData("", false)]
    public async Task The_OrganizationScope_setting_takes_one_of_its_two_values(string value, bool accepted)
    {
        var command = new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, value);
        if (accepted)
            await Send(command);
        else
            Assert.Contains("What unit and division scope cover must be one of: AgencyWide, Units.",
                (await Assert.ThrowsAsync<ValidationException>(() => Send(command))).Message);
    }

    [Fact]
    public async Task The_validator_checks_the_fields()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateOrgUnitCommand("", null, OrgUnitKind.Unit, null, null)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateOrgUnitCommand(new string('n', OrgUnit.NameMaxLength + 1), null, OrgUnitKind.Unit, null, null)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateOrgUnitCommand("Patrol", new string('c', OrgUnit.CodeMaxLength + 1), OrgUnitKind.Unit, null, null)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateOrgUnitCommand("Patrol", null, (OrgUnitKind)9, null, null)));

        await using var db = CreateDb();
        Assert.False(await db.OrgUnits.AnyAsync());
    }
}
