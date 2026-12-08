using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.ScreenInCase;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, "Case units" (decision D10): cases are routed to the agency's units instead of the retired
/// investigative unit picklist. A case is assigned only to an active unit of its agency, keeps the name of a unit that
/// is later deactivated, and <see cref="SeedDefaultOrgUnitsCommand"/> gives an agency with no units the six former
/// default investigative units.
/// </summary>
public sealed class CaseUnitTests : OrganizationHarness
{
    private readonly CaseDirectory _cases = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICaseAssigneeDirectory>(_cases);
        services.AddScoped<ILifecyclePolicy<Incident>>(_ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        services.AddScoped<IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<IArrestRepository, Shared.Infrastructure.Arrests.EfArrestRepository>();
        services.AddScoped<ICitationRepository, Shared.Infrastructure.Citations.EfCitationRepository>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
    }

    /// <summary>An open incident of agency A; opening it opens its case (the default intake).</summary>
    private async Task<Guid> OpenCaseAsync()
    {
        _cases.Add(OfficerA, AgencyA);
        await using (var db = CreateDb())
        {
            if (!await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields))
            {
                db.AgencyConfigurations.Add(new AgencyConfiguration(
                    JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
                await db.SaveChangesAsync();
            }
            // Reports open without review here (report approval, 1.1, is on by default since #250).
            TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA);
        }

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        await Send(new OpenIncidentCommand(incident.Id));

        await using var reload = CreateDb();
        return await reload.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incident.Id).Select(c => c.Id).SingleAsync();
    }

    [Fact]
    public async Task A_case_is_assigned_to_one_of_the_agencys_units_and_lists_its_name()
    {
        var unit = await CreateUnitAsync("Property Crimes", code: "PropertyCrimes");
        var caseId = await OpenCaseAsync();

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, OfficerA, unit, "Rotation"));

        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.All)));
        Assert.Equal((unit, "Property Crimes"), (row.AssignedUnitId!.Value, row.AssignedUnitName));
        await using var db = CreateDb();
        Assert.Equal(unit, (await db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId)).AssignedUnitId);
    }

    [Fact]
    public async Task Screening_a_case_into_a_unit_leaves_it_unassigned_in_that_unit()
    {
        var unit = await CreateUnitAsync("Narcotics");
        var caseId = await OpenCaseAsync();

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ScreenInCaseCommand(caseId, unit, InvestigatorUserId: null));

        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Unassigned)));
        Assert.Equal((unit, "Narcotics"), (row.AssignedUnitId!.Value, row.AssignedUnitName));
    }

    [Fact]
    public async Task An_inactive_unit_or_another_agencys_unit_is_refused()
    {
        var retired = await CreateUnitAsync("Vice");
        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(retired));
        var theirs = await CreateUnitAsync("Their burglary unit", agencyId: AgencyB);
        var caseId = await OpenCaseAsync();

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        foreach (var bad in new[] { retired, theirs, Guid.NewGuid() })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AssignCaseCommand(caseId, OfficerA, bad, null)));
            Assert.Equal("Choose an active unit.", refused.Message);
            Assert.Equal("Choose an active unit.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new ScreenInCaseCommand(caseId, bad, null)))).Message);
        }

        Assert.Null(Assert.Single(await Send(new GetCasesQuery(CaseQueue.All))).AssignedUnitId);
    }

    [Fact]
    public async Task A_case_keeps_the_name_of_a_unit_deactivated_after_it_was_routed_there()
    {
        var unit = await CreateUnitAsync("Auto Theft");
        var caseId = await OpenCaseAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, OfficerA, unit, null));

        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(unit));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Equal("Auto Theft", Assert.Single(await Send(new GetCasesQuery(CaseQueue.All))).AssignedUnitName);
    }

    [Fact]
    public async Task Seeding_gives_an_agency_with_no_units_the_six_default_investigative_units()
    {
        AsAdminA();
        Assert.Equal(6, await Send(new SeedDefaultOrgUnitsCommand()));

        var units = await Send(new GetOrgUnitsQuery());
        Assert.Equal(
            ["Crimes Against Persons", "Juvenile", "Narcotics", "Patrol Follow-up", "Property Crimes", "Traffic Investigations"],
            units.Select(u => u.Name));
        Assert.All(units, u => Assert.Equal((OrgUnitKind.Unit, (Guid?)null, 0, true), (u.Kind, u.ParentId, u.Depth, u.IsActive)));
        Assert.Equal(
            new HashSet<string> { "CrimesAgainstPersons", "PropertyCrimes", "Juvenile", "Narcotics", "TrafficInvestigations", "PatrolFollowUp" },
            units.Select(u => u.Code!).ToHashSet());

        await using var db = CreateDb();
        Assert.Equal(6, await db.AuditLogReadModels.CountAsync(a => a.RecordType == "Unit" && a.ActionType == OrgUnitChanges.Created));

        // The seeded units route cases like any other.
        var caseId = await OpenCaseAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new AssignCaseCommand(caseId, OfficerA, units.Single(u => u.Code == "PropertyCrimes").Id, null));
        Assert.Equal("Property Crimes", Assert.Single(await Send(new GetCasesQuery(CaseQueue.All))).AssignedUnitName);
    }

    [Fact]
    public async Task Seeding_again_or_seeding_an_agency_that_has_units_creates_nothing()
    {
        AsAdminA();
        Assert.Equal(6, await Send(new SeedDefaultOrgUnitsCommand()));
        Assert.Equal(0, await Send(new SeedDefaultOrgUnitsCommand()));

        // An agency whose only unit is inactive still has a structure of its own.
        var retired = await CreateUnitAsync("Old unit", agencyId: AgencyB);
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await Send(new DeactivateOrgUnitCommand(retired));
        Assert.Equal(0, await Send(new SeedDefaultOrgUnitsCommand()));

        await using var db = CreateDb();
        Assert.Equal(6, await db.OrgUnits.IgnoreQueryFilters().CountAsync(u => u.AgencyId == AgencyA));
        Assert.Equal(1, await db.OrgUnits.IgnoreQueryFilters().CountAsync(u => u.AgencyId == AgencyB));
    }

    [Fact]
    public async Task Each_agency_seeds_its_own_units()
    {
        AsAdminA();
        await Send(new SeedDefaultOrgUnitsCommand());
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        Assert.Equal(6, await Send(new SeedDefaultOrgUnitsCommand()));

        var theirs = (await Send(new GetOrgUnitsQuery())).Select(u => u.Id).ToHashSet();
        AsAdminA();
        var ours = (await Send(new GetOrgUnitsQuery())).Select(u => u.Id).ToHashSet();
        Assert.Equal(6, theirs.Count);
        Assert.Empty(theirs.Intersect(ours));
    }

    [Fact]
    public async Task Only_admin_org_holders_seed_the_default_units()
    {
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SeedDefaultOrgUnitsCommand()));

        await using var db = CreateDb();
        Assert.False(await db.OrgUnits.IgnoreQueryFilters().AnyAsync());
    }

    private sealed class CaseDirectory : ICaseAssigneeDirectory
    {
        private readonly Dictionary<Guid, Guid> _agencyByUser = [];

        public void Add(Guid userId, Guid agencyId) => _agencyByUser[userId] = agencyId;

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_agencyByUser
                .Where(x => x.Value == agencyId)
                .Select(x => new CaseAssigneeDto(x.Key, x.Key.ToString(), RoleNames.Investigator))
                .ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult(_agencyByUser.TryGetValue(userId, out var a) && a == agencyId);
    }
}
