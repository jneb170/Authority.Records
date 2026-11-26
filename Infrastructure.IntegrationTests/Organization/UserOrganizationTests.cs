using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, "What the structure gives the rest of the code": <see cref="IUserOrganization"/> answers, for a user on
/// an agency-local date, the primary unit, the units, the supervised units, the unit, supervised and division subtrees
/// and the units with their ancestors. It is cached per agency, and the unit and assignment commands drop the cache.
/// </summary>
public sealed class UserOrganizationTests : OrganizationHarness
{
    [Fact]
    public void A_user_with_no_assignment_has_no_place()
    {
        var place = Organization(o => o.For(AgencyA, OfficerA));

        Assert.Null(place.PrimaryUnitId);
        Assert.Empty(place.Units);
        Assert.Empty(place.SupervisedUnits);
        Assert.Empty(place.UnitSubtree);
        Assert.Empty(place.SupervisedSubtree);
        Assert.Empty(place.DivisionSubtree);
        Assert.Empty(place.UnitsAndAncestors);
        Assert.Equal((AgencyA, OfficerA), (place.AgencyId, place.UserId));
    }

    [Fact]
    public async Task The_place_names_the_primary_unit_the_supervised_units_and_each_subtree()
    {
        // Patrol (division) > Squad A > Team 1, and Squad B beside it.
        // Investigations (top level, no division) > Vice > Vice Nights.
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var squadA = await CreateUnitAsync("Squad A", patrol);
        var squadB = await CreateUnitAsync("Squad B", patrol);
        var team = await CreateUnitAsync("Team 1", squadA);
        var investigations = await CreateUnitAsync("Investigations");
        var vice = await CreateUnitAsync("Vice", investigations);
        var viceNights = await CreateUnitAsync("Vice Nights", vice);

        await AssignAsync(OfficerA, squadA, Today.AddDays(-5));
        await AssignAsync(OfficerA, vice, Today.AddDays(-5), Today.AddDays(5), AssignmentKind.Temporary, AssignmentPosition.Supervisor);

        var place = Organization(o => o.For(AgencyA, OfficerA, Today));

        Assert.Equal(squadA, place.PrimaryUnitId);
        Assert.Equal(new HashSet<Guid> { squadA, vice }, place.Units);
        Assert.Equal(new HashSet<Guid> { vice }, place.SupervisedUnits);
        Assert.Equal(new HashSet<Guid> { squadA, team, vice, viceNights }, place.UnitSubtree);
        Assert.Equal(new HashSet<Guid> { vice, viceNights }, place.SupervisedSubtree);
        // Squad A's division is Patrol; Vice has no division above it, so its top-level ancestor stands in.
        Assert.Equal(new HashSet<Guid> { patrol, squadA, squadB, team, investigations, vice, viceNights }, place.DivisionSubtree);
        Assert.Equal(new HashSet<Guid> { patrol, squadA, investigations, vice }, place.UnitsAndAncestors);
    }

    [Fact]
    public async Task A_unit_of_kind_division_starts_its_own_division_scope()
    {
        var bureau = await CreateUnitAsync("Operations Bureau", kind: OrgUnitKind.Division);
        var patrol = await CreateUnitAsync("Patrol Division", bureau, OrgUnitKind.Division);
        var squad = await CreateUnitAsync("Squad A", patrol);
        var traffic = await CreateUnitAsync("Traffic Division", bureau, OrgUnitKind.Division);
        await AssignAsync(OfficerA, squad, Today.AddDays(-1));

        var place = Organization(o => o.For(AgencyA, OfficerA));

        // The nearest division, not the one at the top.
        Assert.Equal(new HashSet<Guid> { patrol, squad }, place.DivisionSubtree);
        Assert.DoesNotContain(traffic, place.DivisionSubtree);
        Assert.DoesNotContain(bureau, place.DivisionSubtree);
    }

    [Fact]
    public async Task The_place_follows_the_date_end_dates_inclusive()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-10), Today);
        await AssignAsync(OfficerA, traffic, Today.AddDays(1));

        Assert.Null(Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(-11))).PrimaryUnitId);
        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA, Today)).PrimaryUnitId);
        Assert.Equal(traffic, Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(1))).PrimaryUnitId);
        Assert.Equal(traffic, Organization(o => o.For(AgencyA, OfficerA, Today.AddYears(3))).PrimaryUnitId);

        // Without a date: today in the agency's time zone.
        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId);
    }

    [Fact]
    public async Task A_cancelled_assignment_gives_no_place()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var future = await AssignAsync(OfficerA, patrol, Today.AddDays(3));
        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(3))).PrimaryUnitId);

        await Send(new CancelAssignmentCommand(future));

        Assert.Null(Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(3))).PrimaryUnitId);
    }

    [Fact]
    public async Task An_assignment_in_one_agency_means_nothing_in_another()
    {
        var patrol = await CreateUnitAsync("Patrol");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-1));

        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId);
        Assert.Null(Organization(o => o.For(AgencyB, OfficerA)).PrimaryUnitId);
        Assert.Null(Organization(o => o.For(Guid.Empty, OfficerA)).PrimaryUnitId);
        Assert.Null(Organization(o => o.For(AgencyA, Guid.Empty)).PrimaryUnitId);
    }

    [Fact]
    public async Task The_structure_is_cached_and_the_commands_drop_the_cache()
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var squad = await CreateUnitAsync("Squad A", patrol);
        Assert.Null(Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId); // loads and caches the structure

        // A write that goes around the commands is not seen while the cache holds...
        await using (var db = CreateDb())
        {
            var unit = await db.OrgUnits.SingleAsync(u => u.Id == squad);
            var personnel = Personnel.Create(JurisdictionId, AgencyA, OfficerA);
            personnel.Assign(unit, AssignmentPosition.Member, AssignmentKind.Primary, null, Today.AddDays(-1), null, AdminA, DateTime.UtcNow);
            db.Personnel.Add(personnel);
            await db.SaveChangesAsync();
        }
        Assert.Null(Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId);

        // ...and any unit command drops it.
        await CreateUnitAsync("Traffic");
        var place = Organization(o => o.For(AgencyA, OfficerA));
        Assert.Equal(squad, place.PrimaryUnitId);
        Assert.Equal(new HashSet<Guid> { patrol, squad }, place.DivisionSubtree);

        // A move changes the division at once.
        await Send(new UpdateOrgUnitCommand(squad, "Squad A", null, OrgUnitKind.Unit, null, null, (await UnitAsync(squad)).Version));
        Assert.Equal(new HashSet<Guid> { squad }, Organization(o => o.For(AgencyA, OfficerA)).DivisionSubtree);
    }

    [Fact]
    public async Task Assigning_ending_and_cancelling_take_effect_at_once()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        Assert.Null(Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId);

        var assignment = await AssignAsync(OfficerA, patrol, Today.AddDays(-5));
        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA)).PrimaryUnitId);
        Assert.Equal(patrol, Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(30))).PrimaryUnitId);

        await Send(new EndAssignmentCommand(assignment, Today.AddDays(10)));
        Assert.Null(Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(30))).PrimaryUnitId);

        var acting = await AssignAsync(OfficerA, traffic, Today.AddDays(2), kind: AssignmentKind.Temporary, position: AssignmentPosition.Supervisor);
        Assert.Contains(traffic, Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(2))).SupervisedUnits);

        await Send(new CancelAssignmentCommand(acting));
        Assert.Empty(Organization(o => o.For(AgencyA, OfficerA, Today.AddDays(2))).SupervisedUnits);
    }

    [Fact]
    public async Task Today_is_the_agencys_own_date()
    {
        // Kiritimati is UTC+14 and Pago Pago UTC-11: 25 hours apart, so never the same calendar date.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Kiritimati"));
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Pacific/Pago_Pago"));

        var ahead = Organization(o => o.TodayIn(AgencyA));
        var behind = Organization(o => o.TodayIn(AgencyB));
        Assert.InRange(ahead.DayNumber - behind.DayNumber, 1, 2);
    }
}
