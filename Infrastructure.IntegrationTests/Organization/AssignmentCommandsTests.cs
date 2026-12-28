using Infrastructure.IntegrationTests.Identity;
using Modules.Records.Application.Roles.Queries.GetAgencyRoles;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, decision D7: dated assignments through the real pipeline and database. At most one primary covers any
/// date, an assignment ends on or after its start, only one that has not started can be cancelled, the unit and shift
/// must be active and the agency's own, nobody changes their own assignments, and the history is kept.
/// </summary>
public sealed class AssignmentCommandsTests : OrganizationHarness
{
    [Fact]
    public async Task The_first_assignment_creates_the_persons_record_and_later_ones_add_to_it()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        var shift = await Send(new CreateShiftCommand("Days", new TimeOnly(6, 0), new TimeOnly(14, 0)));

        var primary = await AssignAsync(OfficerA, patrol, Today.AddDays(-10), shiftId: shift);
        var temporary = await AssignAsync(OfficerA, traffic, Today.AddDays(-2), Today.AddDays(5), AssignmentKind.Temporary, AssignmentPosition.Supervisor);

        await using (var db = CreateDb())
        {
            var personnel = await db.Personnel.AsNoTracking().SingleAsync();
            Assert.Equal((AgencyA, OfficerA), (personnel.AgencyId, personnel.UserId));
            Assert.Equal(2, personnel.Assignments.Count);
            Assert.All(personnel.Assignments, a => Assert.Equal(AdminA, a.AssignedByUserId));
        }

        var assignments = await Send(new GetUserAssignmentsQuery(OfficerA));
        Assert.Equal([temporary, primary], assignments.Select(a => a.Id)); // newest first
        Assert.Equal(("Traffic", AssignmentPosition.Supervisor, AssignmentKind.Temporary, true),
            (assignments[0].UnitName, assignments[0].Position, assignments[0].Kind, assignments[0].IsCurrent));
        Assert.Equal(("Patrol", "Days", (DateOnly?)null), (assignments[1].UnitName, assignments[1].ShiftName, assignments[1].EndsOn));
    }

    [Fact]
    public async Task A_second_primary_covering_the_same_days_is_refused_and_one_after_it_is_not()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-10), Today.AddDays(10));

        var refused = await Assert.ThrowsAsync<DomainException>(() => AssignAsync(OfficerA, traffic, Today.AddDays(10)));
        Assert.Equal("assignment.primary-overlap", refused.Code);

        await AssignAsync(OfficerA, traffic, Today.AddDays(11));
        await AssignAsync(OfficerA, traffic, Today, Today.AddDays(3), AssignmentKind.Temporary);
        Assert.Equal(3, (await Send(new GetUserAssignmentsQuery(OfficerA))).Count);
    }

    [Fact]
    public async Task An_assignment_ends_on_or_after_its_start()
    {
        var patrol = await CreateUnitAsync("Patrol");
        await Assert.ThrowsAsync<ValidationException>(() => AssignAsync(OfficerA, patrol, Today, Today.AddDays(-1)));

        var assignment = await AssignAsync(OfficerA, patrol, Today.AddDays(-5));
        Assert.Equal("assignment.dates", (await Assert.ThrowsAsync<DomainException>(() =>
            EndAssignmentAsync(assignment, Today.AddDays(-6)))).Code);

        await EndAssignmentAsync(assignment, Today.AddDays(2));
        Assert.Equal(Today.AddDays(2), Assert.Single(await Send(new GetUserAssignmentsQuery(OfficerA))).EndsOn);
    }

    [Fact]
    public async Task An_assignment_that_has_already_ended_keeps_its_history()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var past = await AssignAsync(OfficerA, patrol, Today.AddDays(-30), Today.AddDays(-10));

        Assert.Equal("assignment.ended", (await Assert.ThrowsAsync<DomainException>(() =>
            EndAssignmentAsync(past, Today.AddDays(5)))).Code);
        Assert.Equal(Today.AddDays(-10), Assert.Single(await Send(new GetUserAssignmentsQuery(OfficerA))).EndsOn);
    }

    [Fact]
    public async Task Only_an_assignment_starting_today_or_later_can_be_cancelled_and_it_stays_in_the_history()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var started = await AssignAsync(OfficerA, patrol, Today.AddDays(-1));
        var future = await AssignAsync(OfficerA, patrol, Today.AddDays(3), kind: AssignmentKind.Temporary);

        Assert.Equal("assignment.started", (await Assert.ThrowsAsync<DomainException>(() => CancelAssignmentAsync(started))).Code);

        await CancelAssignmentAsync(future);

        var history = await Send(new GetUserAssignmentsQuery(OfficerA));
        Assert.Equal(2, history.Count);
        var cancelled = history.Single(a => a.Id == future);
        Assert.True(cancelled.IsCancelled);
        Assert.False(cancelled.IsCurrent);

        await using var db = CreateDb();
        var stored = (await db.Personnel.AsNoTracking().SingleAsync()).Assignments.Single(a => a.Id == future);
        Assert.Equal(AdminA, stored.CancelledByUserId);
        Assert.NotNull(stored.CancelledAtUtc);
    }

    [Fact]
    public async Task An_assignment_that_starts_today_can_be_withdrawn_at_once()
    {
        var internalAffairs = await CreateUnitAsync("Internal Affairs");
        var mistaken = await AssignAsync(OfficerA, internalAffairs, Today, kind: AssignmentKind.Temporary);

        AsAdminA();
        await CancelAssignmentAsync(mistaken);

        var stored = Assert.Single(await Send(new GetUserAssignmentsQuery(OfficerA)));
        Assert.Equal((true, false), (stored.IsCancelled, stored.IsCurrent));
    }

    [Fact]
    public async Task A_transfer_ends_one_primary_and_starts_another_and_both_stay_in_the_history()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        var first = await AssignAsync(OfficerA, patrol, Today.AddDays(-100));

        await EndAssignmentAsync(first, Today);
        var second = await AssignAsync(OfficerA, traffic, Today.AddDays(1));

        var history = await Send(new GetUserAssignmentsQuery(OfficerA));
        Assert.Equal([second, first], history.Select(a => a.Id));
        Assert.Equal((Today.AddDays(-100), (DateOnly?)Today, true), (history[1].StartsOn, history[1].EndsOn, history[1].IsCurrent));
        Assert.False(history[0].IsCurrent);

        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA, Today)).PrimaryUnitId);
        Assert.Equal(traffic, Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(1))).PrimaryUnitId);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Assignment").OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal([PersonnelAssignmentChanges.Assigned, PersonnelAssignmentChanges.Ended, PersonnelAssignmentChanges.Assigned],
            audit.Select(a => a.ActionType));
        Assert.StartsWith("Primary member of Patrol from ", audit[0].Message);
        Assert.All(audit, a => Assert.Equal((AgencyA, AdminA), (a.AgencyId!.Value, a.UserId!.Value)));
    }

    [Fact]
    public async Task Nobody_changes_their_own_assignments()
    {
        var patrol = await CreateUnitAsync("Patrol");

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AssignAsync(AdminA, patrol, Today));
        Assert.Contains("Nobody changes their own assignments", refused.Message);

        // Another administrator assigns them; they still cannot end or cancel it themselves.
        var secondAdmin = Guid.NewGuid();
        Directory.Add(secondAdmin, AgencyA, "Second Admin", RoleNames.Admin);
        ActAs(secondAdmin, AgencyA, RoleNames.Admin);
        var current = await Send(new AssignUserCommand(AdminA, patrol, AssignmentPosition.Member, AssignmentKind.Primary, null, Today.AddDays(-1), null));
        var future = await Send(new AssignUserCommand(AdminA, patrol, AssignmentPosition.Supervisor, AssignmentKind.Temporary, null, Today.AddDays(5), null));

        AsAdminA();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => EndAssignmentAsync(current, Today));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CancelAssignmentAsync(future));
        Assert.All(await Send(new GetUserAssignmentsQuery(AdminA)), a => Assert.False(a.IsCancelled));
        Assert.All(await Send(new GetUserAssignmentsQuery(AdminA)), a => Assert.Null(a.EndsOn));
    }

    [Fact]
    public async Task Only_the_agencys_own_users_can_be_assigned()
    {
        var patrol = await CreateUnitAsync("Patrol");

        Assert.Equal("User record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => AssignAsync(OfficerB, patrol, Today))).Message);
        Assert.Equal("User record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => AssignAsync(Guid.NewGuid(), patrol, Today))).Message);

        await using var db = CreateDb();
        Assert.False(await db.Personnel.IgnoreQueryFilters().AnyAsync());
    }

    [Fact]
    public async Task Only_active_units_and_shifts_of_the_agency_can_be_assigned()
    {
        var retired = await CreateUnitAsync("Retired");
        await Send(new DeactivateOrgUnitCommand(retired));
        var theirs = await CreateUnitAsync("Their patrol", agencyId: AgencyB);
        var patrol = await CreateUnitAsync("Patrol");
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        var theirShift = await Send(new CreateShiftCommand("Days", new TimeOnly(6, 0), new TimeOnly(14, 0)));
        AsAdminA();

        Assert.Equal("assignment.unit-inactive", (await Assert.ThrowsAsync<DomainException>(() => AssignAsync(OfficerA, retired, Today))).Code);
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => AssignAsync(OfficerA, theirs, Today))).Message);
        Assert.Equal("Shift record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AssignAsync(OfficerA, patrol, Today, shiftId: theirShift))).Message);

        Assert.Empty(await Send(new GetUserAssignmentsQuery(OfficerA)));
    }

    [Fact]
    public async Task Another_agencys_assignments_are_not_found()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var assignment = await AssignAsync(OfficerA, patrol, Today.AddDays(5));

        ActAs(AdminB, AgencyB, RoleNames.Admin);
        Assert.Equal("Assignment record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EndAssignmentAsync(assignment, Today.AddDays(6)))).Message);
        Assert.Equal("Assignment record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CancelAssignmentAsync(assignment))).Message);
        Assert.Empty(await Send(new GetUserAssignmentsQuery(OfficerA)));
        Assert.Equal("Assignment record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CancelAssignmentAsync(Guid.NewGuid()))).Message);
    }

    [Fact]
    public async Task An_assignment_changed_since_it_was_read_is_neither_ended_nor_cancelled()
    {
        // The owner's ruling of 13 December (1.3R): two administrators with the same person open don't undo each other.
        var patrol = await CreateUnitAsync("Patrol");
        var current = await AssignAsync(OfficerA, patrol, Today.AddDays(-3));
        var coming = await AssignAsync(OfficerA, patrol, Today.AddDays(5), kind: AssignmentKind.Temporary);
        var read = await Send(new GetUserAssignmentsQuery(OfficerA));
        var version = Assert.Single(read.Select(a => a.Version).Distinct());

        await Send(new EndAssignmentCommand(current, Today.AddDays(10), version));

        async Task RefusedAsync(IRequest change)
        {
            var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(change));
            Assert.StartsWith("Someone else changed this person's assignments since you read them.", refused.Message);
        }
        await RefusedAsync(new EndAssignmentCommand(current, Today.AddDays(2), version));
        await RefusedAsync(new CancelAssignmentCommand(coming, version));

        var now = await Send(new GetUserAssignmentsQuery(OfficerA));
        Assert.Equal(Today.AddDays(10), now.Single(a => a.Id == current).EndsOn);
        Assert.False(now.Single(a => a.Id == coming).IsCancelled);

        // Read again, it is changed; another person's changes in between are no matter.
        await AssignAsync(OfficerA2, patrol, Today);
        await Send(new CancelAssignmentCommand(coming, now[0].Version));
        Assert.True((await Send(new GetUserAssignmentsQuery(OfficerA))).Single(a => a.Id == coming).IsCancelled);
    }

    [Fact]
    public async Task Personnel_gives_the_nearest_end_of_a_unit_assignment_and_of_a_role()
    {
        // The owner's ruling of 9 December (1.3R): what is about to end is seen on the list.
        var patrol = await CreateUnitAsync("Patrol");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-30), Today.AddDays(-1)); // over
        await AssignAsync(OfficerA, patrol, Today, Today.AddDays(20));
        await AssignAsync(OfficerA, patrol, Today.AddDays(2), Today.AddDays(9), AssignmentKind.Temporary); // still to start, ends first
        var cancelled = await AssignAsync(OfficerA, patrol, Today.AddDays(1), Today.AddDays(3), AssignmentKind.Temporary);
        await CancelAssignmentAsync(cancelled);
        await AssignAsync(OfficerA2, patrol, Today); // for good
        Directory.Hold(OfficerA2, Today, HeldRole.Standing(RoleNames.Officer),
            new HeldRole(RoleNames.Supervisor, Today, Today.AddDays(6)), new HeldRole(RoleNames.Records, Today.AddDays(1), Today.AddDays(4)));

        var people = (await Send(new GetPersonnelQuery())).ToDictionary(p => p.UserId);

        Assert.Equal((Today.AddDays(9), (DateOnly?)null), (people[OfficerA].UnitEndsOn, people[OfficerA].RoleEndsOn));
        Assert.Equal(((DateOnly?)null, Today.AddDays(4)), (people[OfficerA2].UnitEndsOn, people[OfficerA2].RoleEndsOn));
        Assert.Equal(((DateOnly?)null, (DateOnly?)null), (people[OfficerA3].UnitEndsOn, people[OfficerA3].RoleEndsOn));

        // Who holds what, and until when, is for a holder of admin.users alone, as their roles are.
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        await Send(RoleSaves.Of(RoleNames.Supervisor, [.. supervisor.Permissions, Permissions.AdminOrg], supervisor.Version));
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        people = (await Send(new GetPersonnelQuery())).ToDictionary(p => p.UserId);
        Assert.Equal(Today.AddDays(9), people[OfficerA].UnitEndsOn);
        Assert.Null(people[OfficerA2].RoleEndsOn);
        Assert.Empty(people[OfficerA2].Roles);
    }

    [Fact]
    public async Task Personnel_lists_every_user_of_the_agency_with_their_primary_unit_today()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-3));
        await AssignAsync(OfficerA2, traffic, Today.AddDays(-3), kind: AssignmentKind.Temporary); // no primary
        await AssignAsync(OfficerA3, traffic, Today.AddDays(2)); // not yet

        var personnel = (await Send(new GetPersonnelQuery())).ToDictionary(p => p.UserId);

        Assert.Equal(new HashSet<Guid> { AdminA, OfficerA, OfficerA2, OfficerA3, SupervisorA }, personnel.Keys.ToHashSet());
        Assert.Equal((patrol, "Patrol"), (personnel[OfficerA].PrimaryUnitId!.Value, personnel[OfficerA].PrimaryUnitName));
        Assert.Null(personnel[OfficerA2].PrimaryUnitId);
        Assert.Null(personnel[OfficerA3].PrimaryUnitId);
        Assert.Null(personnel[AdminA].PrimaryUnitName);
        Assert.Equal([RoleNames.Officer], personnel[OfficerA].Roles);
    }

    [Fact]
    public async Task Without_admin_users_the_personnel_list_leaves_out_emails_and_roles()
    {
        // An agency gives admin.org to its supervisors (a personnel clerk's job), not admin.users.
        AsAdminA();
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        await Send(RoleSaves.Of(
            RoleNames.Supervisor, [.. supervisor.Permissions, Permissions.AdminOrg], supervisor.Version));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        var officer = (await Send(new GetPersonnelQuery())).Single(p => p.UserId == OfficerA);
        Assert.Equal(((string?)null, 0), (officer.Email, officer.Roles.Count));

        AsAdminA();
        Assert.Equal([RoleNames.Officer], (await Send(new GetPersonnelQuery())).Single(p => p.UserId == OfficerA).Roles);
    }

    [Fact]
    public async Task Without_admin_users_a_sign_in_name_standing_in_for_a_missing_name_is_not_shown()
    {
        // An account with no name and no email is listed by its sign-in name, often an email address: the lists of
        // someone without admin.users hide emails, so they must not show it as the name either (access review, 1.3).
        var nameless = Guid.NewGuid();
        Directory.AddNameless(nameless, AgencyA, "clerk.jones@agency.example", RoleNames.Officer);
        var patrol = await CreateUnitAsync("Patrol");
        await AssignAsync(nameless, patrol, Today.AddDays(-1));

        AsAdminA();
        var supervisor = (await Send(new GetAgencyRolesQuery())).Single(r => r.Name == RoleNames.Supervisor);
        await Send(RoleSaves.Of(
            RoleNames.Supervisor, [.. supervisor.Permissions, Permissions.AdminOrg], supervisor.Version));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        Assert.Equal("User without a name", (await Send(new GetPersonnelQuery())).Single(p => p.UserId == nameless).DisplayName);
        Assert.Equal("User without a name", (await Send(new GetUnitMembersQuery(patrol))).Single(m => m.UserId == nameless).DisplayName);

        AsAdminA();
        Assert.Equal("clerk.jones@agency.example", (await Send(new GetPersonnelQuery())).Single(p => p.UserId == nameless).DisplayName);
    }

    [Fact]
    public async Task Unit_members_on_a_date_supervisors_first_with_units_beneath_when_asked()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var squad = await CreateUnitAsync("Squad A", patrol);
        await AssignAsync(OfficerA, patrol, Today.AddDays(-3));
        await AssignAsync(SupervisorA, patrol, Today.AddDays(-3), position: AssignmentPosition.Supervisor);
        await AssignAsync(OfficerA2, squad, Today.AddDays(-3));
        await AssignAsync(OfficerA3, patrol, Today.AddDays(10));

        var today = await Send(new GetUnitMembersQuery(patrol));
        Assert.Equal([SupervisorA, OfficerA], today.Select(m => m.UserId));
        Assert.Equal(("Sam Sergeant", AssignmentPosition.Supervisor), (today[0].DisplayName, today[0].Assignment.Position));

        var withSquad = await Send(new GetUnitMembersQuery(patrol, IncludeUnitsBeneath: true));
        Assert.Equal([SupervisorA, OfficerA2, OfficerA], withSquad.Select(m => m.UserId));
        Assert.Equal("Squad A", withSquad.Single(m => m.UserId == OfficerA2).Assignment.UnitName);

        var later = await Send(new GetUnitMembersQuery(patrol, Today.AddDays(10)));
        Assert.Contains(later, m => m.UserId == OfficerA3);
        Assert.Empty(await Send(new GetUnitMembersQuery(patrol, Today.AddDays(-4))));
    }

    [Fact]
    public async Task Only_admin_org_holders_manage_assignments()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var assignment = await AssignAsync(OfficerA, patrol, Today.AddDays(3));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new AssignUserCommand(OfficerA2, patrol, AssignmentPosition.Member, AssignmentKind.Primary, null, Today, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => EndAssignmentAsync(assignment, Today.AddDays(4)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CancelAssignmentAsync(assignment));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetPersonnelQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetUserAssignmentsQuery(OfficerA)));
        Assert.False(CurrentUserHas(Permissions.AdminOrg));
    }
}
