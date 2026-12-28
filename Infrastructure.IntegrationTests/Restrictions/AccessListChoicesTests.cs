using Infrastructure.IntegrationTests.Organization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3R PR 10: whom a record's access list may name, and that the list takes everybody the choices offer.
/// </summary>
public sealed class AccessListChoicesTests : OrganizationHarness
{
    // Marking a record releases the lock of somebody who loses sight of it: nobody holds one here.
    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserRecordAccess>(new NobodyHoldsALock());

    private sealed class NobodyHoldsALock : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No lock is held in these tests.");
    }

    [Fact]
    public async Task The_choices_are_the_agencys_named_users_and_active_units_for_those_who_may_restrict_a_record()
    {
        var nameless = Guid.NewGuid();
        Directory.AddNameless(nameless, AgencyA, "nameless.signin", RoleNames.Officer);
        var outsider = Guid.NewGuid();
        Directory.AddFromAnotherJurisdiction(outsider, AgencyA, "Xavier Elsewhere", RoleNames.Officer);
        Directory.AddInactive(Guid.NewGuid(), AgencyA, "Rita Retired", RoleNames.Officer);
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var burglary = await CreateUnitAsync("Burglary", investigations);
        var closed = await CreateUnitAsync("Vice", investigations);
        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(closed));
        await Send(new SetBadgeNumberCommand(OfficerA, "a-1"));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        var choices = await Send(new GetAccessListChoicesQuery());

        Assert.Equal(["Alice Admin", "Olga Officer", "Oscar Officer", "Owen Officer", "Sam Sergeant"], choices.Users.Select(u => u.Name));
        Assert.Equal("A-1", choices.Users.Single(u => u.UserId == OfficerA).BadgeNumber);
        Assert.Equal([(investigations, "Investigations", null), (burglary, "Burglary", "Investigations")],
            choices.Units.Select(u => (u.UnitId, u.Name, u.Within)));

        // Who writes reports and cannot restrict one is not given the list, nor is the administrator, who decides nobody's sight of records.
        foreach (var (user, role) in new[] { (OfficerA, RoleNames.Officer), (AdminA, RoleNames.Admin) })
        {
            ActAs(user, AgencyA, role);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetAccessListChoicesQuery()));
        }
    }

    [Fact]
    public async Task Everybody_the_choices_offer_can_be_put_on_a_list_a_member_whose_home_agency_is_another_one_too()
    {
        // The harness's accounts have no home agency on file: each belongs to the agency as a member, which is enough.
        var unit = await CreateUnitAsync("Burglary");
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident.Id, RestrictionCategories.Sensitive, "Names an informant."));
        var choices = await Send(new GetAccessListChoicesQuery());

        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incident.Id,
            choices.Users.Select(u => u.UserId).ToList(), choices.Units.Select(u => u.UnitId).ToList()));

        var listed = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, incident.Id)))!;
        Assert.Equal(choices.Users.Select(u => u.UserId).Order(), listed.Users.Select(u => u.UserId).Order());
        Assert.Equal([unit], listed.Units.Select(u => u.UnitId));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incident.Id, [OfficerB], [])));
    }
}
