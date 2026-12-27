using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, PR 5, third part: a command on an existing record is refused unless the scope at which the user holds the
/// command's permission covers every record it names (<c>ITargetsRecords</c>, <c>RecordScopeBehavior</c>). Own covers what
/// the user wrote; assigned adds what they are the case's investigator or a task assignee on; unit and division add what their
/// units (or division) own, and what no unit owns (D9), once the agency sets <c>OrganizationScope</c> to <c>Units</c> (D8);
/// agency covers every record. A record the user cannot see is "not found" before any scope is asked. Queues show only what
/// their permission reaches, moving a record needs <c>records.route</c> covering the record and the new unit (D38), and a
/// supervisor's override reaches only as far as <c>case.supervise</c> does. Runs the real pipeline, roles, structure and
/// query filters on in-memory SQLite.
/// </summary>
public sealed class CommandScopeTests : OrganizationHarness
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
        // A lock holder's access, which marking a record asks after it saves: nobody here holds a lock, so none is needed.
        services.AddScoped<IUserRecordAccess>(_ => new NoOneElse());
        services.AddSingleton<IMugshotStorageService, MemoryPhotos>();
    }

    /// <summary>
    /// Patrol (a division) holds North and South; Investigations (a division) holds Vice. Officer A works North, A2 South,
    /// A3 Vice; the supervisor works North. One incident by each officer, and one owned by no unit (the unassigned Officer B
    /// of agency A is not used here; the incident is moved off its unit instead).
    /// </summary>
    private sealed record Layout(Guid North, Guid South, Guid Vice, Guid ByA, Guid ByA2, Guid ByA3, Guid Unowned);

    private async Task<Layout> LayoutAsync(bool review = false)
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var north = await CreateUnitAsync("North", patrol);
        var south = await CreateUnitAsync("South", patrol);
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var vice = await CreateUnitAsync("Vice", investigations);
        await AssignAsync(OfficerA, north, Today.AddDays(-30));
        await AssignAsync(OfficerA2, south, Today.AddDays(-30));
        await AssignAsync(OfficerA3, vice, Today.AddDays(-30));
        await AssignAsync(SupervisorA, north, Today.AddDays(-30));

        await using (var db = CreateDb())
        {
            if (!review)
                TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA);
            if (!await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields))
            {
                db.AgencyConfigurations.Add(new AgencyConfiguration(
                    JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
                await db.SaveChangesAsync();
            }
        }

        var byA = await IncidentByAsync(OfficerA);
        var byA2 = await IncidentByAsync(OfficerA2);
        var byA3 = await IncidentByAsync(OfficerA3);
        // The unassigned supervisor's report would have no unit; one by Officer A taken off its unit stands for it.
        var unowned = await IncidentByAsync(OfficerA);
        await using (var db = CreateDb())
        {
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == unowned)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.OwningUnitId, (Guid?)null));
            await db.IncidentReadModels.Where(i => i.Id == unowned)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.OwningUnitId, (Guid?)null));
            // Officer A wrote it, which own scope would cover: the author grant goes, so only "no unit" decides.
            await db.Set<RecordAccessGrant>().Where(g => g.RecordId == unowned).ExecuteDeleteAsync();
        }
        return new Layout(north, south, vice, byA, byA2, byA3, unowned);
    }

    private async Task<Guid> IncidentByAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var id = (await CreateIncidentAsync()).Id;
        AsAdminA();
        return id;
    }

    private async Task UnitsOnAsync()
    {
        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
    }

    /// <summary>
    /// The role as stored, <paramref name="permissions"/> at <paramref name="scope"/> and everything else as agency A holds it:
    /// its legacy set with its default (1.3 PR 6, D26), agency-wide.
    /// </summary>
    private Task RoleHoldsAtAsync(string role, PermissionScope scope, params string[] permissions)
        => SetRolePermissionsAsync(AgencyA, role, RolePermissions.For(role).Union(RolePermissions.Legacy(role))
            .Select(p => permissions.Contains(p) ? PermissionScopes.Grant(p, scope) : p).ToList());

    /// <summary>The incidents among <paramref name="ids"/> whose lock <paramref name="user"/>, as an officer, may take: a command on each.</summary>
    private async Task<HashSet<Guid>> IncidentsLockedAsync(Guid user, params Guid[] ids)
    {
        ActAs(user, AgencyA, RoleNames.Officer);
        var locked = new HashSet<Guid>();
        foreach (var id in ids)
        {
            try
            {
                await Send(new AcquireIncidentLockCommand(id));
                await Send(new ReleaseIncidentLockCommand(id));
                locked.Add(id);
            }
            catch (UnauthorizedAccessException ex)
            {
                Assert.Contains(Permissions.IncidentWrite, ex.Message);
            }
        }
        AsAdminA();
        return locked;
    }

    [Fact]
    public async Task In_a_new_agency_the_default_officer_changes_only_the_reports_they_wrote()
    {
        // Roadmap 1.3 PR 6: agency B never had data before the default role set, so its officers hold incident.write at own
        // scope, whatever OrganizationScope says; agency A's legacy roles still reach every report (D26).
        var otherOfficerB = Guid.NewGuid();
        Directory.Add(otherOfficerB, AgencyB, "Bo Officer", RoleNames.Officer);
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var hers = (await CreateIncidentAsync()).Id;
        await Send(new AcquireIncidentLockCommand(hers));
        await Send(new ReleaseIncidentLockCommand(hers));

        ActAs(otherOfficerB, AgencyB, RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireIncidentLockCommand(hers)));
        Assert.Contains(Permissions.IncidentWrite, refused.Message);
        Assert.Contains("you wrote", refused.Message);

        // A supervisor of the new agency acts on it: unit scope reaches as far as agency until the agency organises by unit.
        ActAs(Guid.NewGuid(), AgencyB, RoleNames.Supervisor);
        await Send(new AcquireIncidentLockCommand(hers));
        await Send(new ReleaseIncidentLockCommand(hers));

        // In agency A, kept on its legacy basis, another officer still may.
        var layout = await LayoutAsync();
        Assert.Equal(4, (await IncidentsLockedAsync(OfficerA, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned)).Count);
    }

    [Theory]
    [InlineData(PermissionScope.Agency, true, true, true, true)]
    [InlineData(PermissionScope.Division, true, true, false, true)]
    [InlineData(PermissionScope.Unit, true, false, false, true)]
    [InlineData(PermissionScope.Assigned, true, false, false, false)]
    [InlineData(PermissionScope.Own, true, false, false, false)]
    public async Task Each_scope_covers_the_commands_on_what_the_spec_says(
        PermissionScope scope, bool own, bool sameDivision, bool otherDivision, bool unowned)
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, scope, Permissions.IncidentWrite);

        var locked = await IncidentsLockedAsync(OfficerA, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned);

        Assert.Equal(own, locked.Contains(layout.ByA));
        Assert.Equal(sameDivision, locked.Contains(layout.ByA2));
        Assert.Equal(otherDivision, locked.Contains(layout.ByA3));
        Assert.Equal(unowned, locked.Contains(layout.Unowned));
    }

    [Theory]
    [InlineData(PermissionScope.Unit)]
    [InlineData(PermissionScope.Division)]
    public async Task Unit_and_division_scope_reach_agency_wide_until_the_agency_organises_access_by_unit(PermissionScope scope)
    {
        var layout = await LayoutAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, scope, Permissions.IncidentWrite);

        Assert.Equal(4, (await IncidentsLockedAsync(OfficerA, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned)).Count);
    }

    [Fact]
    public async Task A_role_stored_before_scopes_and_the_default_roles_act_on_every_record_as_before()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        // A role stored before PR 5 holds bare permission names: agency scope (D24).
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer)]);

        Assert.Equal(4, (await IncidentsLockedAsync(OfficerA, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned)).Count);
        AsAdminA();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationWrite)]);
        Assert.Equal(4, (await IncidentsLockedAsync(OfficerA2, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned)).Count);
    }

    [Fact]
    public async Task Being_the_cases_investigator_brings_a_record_within_assigned_scope_for_commands_too()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Assigned, Permissions.IncidentWrite);
        Assert.DoesNotContain(layout.ByA3, await IncidentsLockedAsync(OfficerA, layout.ByA3));

        await GrantAsync(layout.ByA3, OfficerA, RecordAccessReason.Investigator);

        Assert.Contains(layout.ByA3, await IncidentsLockedAsync(OfficerA, layout.ByA3));
        // A contributor is not assigned (D21).
        await GrantAsync(layout.ByA2, OfficerA, RecordAccessReason.Contributor);
        Assert.DoesNotContain(layout.ByA2, await IncidentsLockedAsync(OfficerA, layout.ByA2));
    }

    [Fact]
    public async Task A_record_the_user_cannot_see_is_not_found_before_any_scope_is_asked()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Select(p => p is Permissions.IncidentRead or Permissions.IncidentWrite ? PermissionScopes.Grant(p, PermissionScope.Own) : p).ToList());

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        // Read at own scope too: the South report is not there for Officer A, so the command cannot tell it exists.
        var notFound = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AcquireIncidentLockCommand(layout.ByA2)));
        Assert.Equal("Incident not found.", notFound.Message);
        // Read agency-wide, written at own scope: seen, and refused.
        AsAdminA();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Own, Permissions.IncidentWrite);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireIncidentLockCommand(layout.ByA2)));
    }

    [Fact]
    public async Task A_link_needs_its_permissions_scope_to_cover_the_citation_and_the_incident_only_to_be_read()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Unit, Permissions.CitationWrite);
        var vices = await CitationByAsync(OfficerA3);
        var citation = await CitationByAsync(OfficerA);
        long viceNumber;
        await using (var db = CreateDb())
            viceNumber = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA3).Select(i => i.RecordNumber).SingleAsync();

        // Officer A's own citation (North) to a Vice incident: the incident is outside their citation.write, and they read it,
        // which is enough for the incident a citation is linked to (the owner's decision of 8 December 2026).
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new LinkCitationToIncidentCommand(citation, layout.ByA3));
        await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [viceNumber]));
        // The citation itself must be within it: a Vice officer's citation is not, whichever incident it is linked to.
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkCitationToIncidentCommand(vices, layout.ByA)));
        Assert.Contains(Permissions.CitationWrite, refused.Message);

        // Incidents read at own scope: the Vice incident is not there for Officer A, so it is not found.
        AsAdminA();
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer).Union(RolePermissions.Legacy(RoleNames.Officer))
            .Select(p => p switch
            {
                Permissions.IncidentRead or Permissions.IncidentWrite => PermissionScopes.Grant(p, PermissionScope.Own),
                Permissions.CitationWrite => PermissionScopes.Grant(p, PermissionScope.Unit),
                _ => p,
            }).ToList());
        var other = await CitationByAsync(OfficerA);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var notFound = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCitationToIncidentCommand(other, layout.ByA3)));
        Assert.Equal("Incident not found.", notFound.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [viceNumber])));
        await Send(new LinkCitationToIncidentCommand(other, layout.ByA));
    }

    [Fact]
    public async Task What_hangs_off_a_record_follows_the_records_scope()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Own, Permissions.RecordsWrite);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);

        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, layout.ByA, "Mine", "Text."));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, layout.ByA2, "Theirs", "Text.")));
    }

    [Fact]
    public async Task A_report_narrative_needs_incident_write_covering_the_report_as_well_as_records_write()
    {
        // records.write agency-wide, incident.write at own scope: the narrative guard asks the incident's write permission
        // record by record, as the incident page's own lock does.
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Own, Permissions.IncidentWrite);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);

        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, layout.ByA, "Mine", "Text."));
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, layout.ByA2, "Theirs", "Text.")));
        Assert.Contains("permission to edit incidents", refused.Message);
    }

    [Fact]
    public async Task Moving_a_record_needs_records_route_covering_the_record_and_the_new_unit()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        var northBeat = await CreateUnitAsync("North beat", layout.North);
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.RecordsRoute);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        // Within North's subtree: allowed.
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA, northBeat));
        // To South, outside it: refused, naming the unit.
        var toSouth = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA, layout.South)));
        Assert.Contains("unit is outside", toSouth.Message);
        // A South record into North: the record is outside it.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA2, layout.North)));

        // At division scope, across Patrol: allowed; to Investigations: refused.
        AsAdminA();
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Division, Permissions.RecordsRoute);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA2, layout.North));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA, layout.Vice)));

        await using var db = CreateDb();
        Assert.Equal(northBeat, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA).Select(i => i.OwningUnitId).SingleAsync());
        Assert.Equal(layout.North, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA2).Select(i => i.OwningUnitId).SingleAsync());
    }

    [Fact]
    public async Task The_review_queue_and_the_decisions_follow_the_approvers_scope()
    {
        var layout = await LayoutAsync(review: true);
        await UnitsOnAsync();
        foreach (var (author, incident) in new[] { (OfficerA, layout.ByA), (OfficerA3, layout.ByA3) })
        {
            ActAs(author, AgencyA, RoleNames.Officer);
            await Send(new SubmitIncidentForReviewCommand(incident));
        }
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.IncidentApprove);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        // The queue lists only the North report; the Vice one is outside the supervisor's incident.approve.
        var queue = await Send(new GetReportsAwaitingReviewQuery(PageSize: 100));
        Assert.Contains(queue.Items, i => i.IncidentId == layout.ByA);
        Assert.DoesNotContain(queue.Items, i => i.IncidentId == layout.ByA3);

        // The review screen offers no decision on it, and the decision is refused.
        var review = await Send(new GetIncidentReviewQuery(layout.ByA3));
        Assert.False(review.Actions.CanApprove);
        Assert.False(review.Actions.CanReturn);
        var reviewId = review.PendingReviewId!.Value;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveIncidentReportCommand(layout.ByA3, reviewId)));

        // The North report is theirs to decide.
        var north = await Send(new GetIncidentReviewQuery(layout.ByA));
        Assert.True(north.Actions.CanApprove);
        await Send(new ApproveIncidentReportCommand(layout.ByA, north.PendingReviewId!.Value));
    }

    [Fact]
    public async Task Records_check_lists_and_acts_only_on_the_reports_its_permission_reaches_and_the_clerk_may_see()
    {
        // Post-MVP item 14: the lists go through WhereVisibleTo and the scope of incident.records-check, and the commands
        // through the same scope (ITargetsRecords).
        var layout = await LayoutAsync(review: true);
        await UnitsOnAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "On"));
        foreach (var (author, incident) in new[] { (OfficerA, layout.ByA), (OfficerA2, layout.ByA2), (OfficerA3, layout.ByA3) })
        {
            ActAs(author, AgencyA, RoleNames.Officer);
            var reviewId = await Send(new SubmitIncidentForReviewCommand(incident));
            AsAdminA();
            await Send(new ApproveIncidentReportCommand(incident, reviewId));
        }
        // The South report is marked Sensitive, which a records clerk does not open by default.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, layout.ByA2, RestrictionCategories.Sensitive, "Officer involved."));

        // A clerk of the whole agency: the North and Vice reports, never the restricted one.
        var clerk = Guid.NewGuid();
        Directory.Add(clerk, AgencyA, "Rita Records", RoleNames.Records);
        ActAs(clerk, AgencyA, RoleNames.Records);
        var all = await Send(new GetReportsForRecordsCheckQuery(PageSize: 100));
        Assert.Equal(new[] { layout.ByA, layout.ByA3 }.Order(), all.Items.Select(i => i.IncidentId).Order());
        Assert.Equal(2, all.ToCheckCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIncidentRecordsCheckQuery(layout.ByA2)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CheckIncidentForRecordsCommand(layout.ByA2, DateTime.UtcNow)));
        // By unit, and by officer.
        Assert.Equal(layout.ByA3, Assert.Single((await Send(new GetReportsForRecordsCheckQuery(UnitId: layout.Vice))).Items).IncidentId);
        var byOfficer = await Send(new GetReportsForRecordsCheckQuery(OfficerUserId: OfficerA));
        Assert.Equal(layout.ByA, Assert.Single(byOfficer.Items).IncidentId);
        Assert.Equal((1, 1, 0), (byOfficer.TotalCount, byOfficer.ToCheckCount, byOfficer.WithOfficerCount));
        Assert.Empty((await Send(new GetReportsForRecordsCheckQuery(ApprovedDaysAgo: 30))).Items);

        // Records' check held for the clerk's units only: a clerk in North lists and checks the North report alone.
        await RoleHoldsAtAsync(RoleNames.Records, PermissionScope.Unit, Permissions.IncidentRecordsCheck);
        await AssignAsync(clerk, layout.North, Today.AddDays(-30));
        ActAs(clerk, AgencyA, RoleNames.Records);
        var north = await Send(new GetReportsForRecordsCheckQuery(PageSize: 100));
        Assert.Equal(layout.ByA, Assert.Single(north.Items).IncidentId);
        Assert.Equal(1, north.ToCheckCount);
        var vice = await Send(new GetIncidentRecordsCheckQuery(layout.ByA3));
        Assert.Equal(RecordsCheckStates.Due, vice.State);
        Assert.False(vice.Actions.CanCheck);
        Assert.False(vice.Actions.CanSendBack);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CheckIncidentForRecordsCommand(layout.ByA3, vice.BasisUtc!.Value)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SendIncidentBackFromRecordsCommand(layout.ByA3, vice.BasisUtc!.Value, "Note.")));

        var mine = await Send(new GetIncidentRecordsCheckQuery(layout.ByA));
        await Send(new SendIncidentBackFromRecordsCommand(layout.ByA, mine.BasisUtc!.Value, "The victim's date of birth is missing."));
        Assert.Equal(layout.ByA, Assert.Single((await Send(new GetReportsForRecordsCheckQuery(RecordsCheckLists.WithOfficer))).Items).IncidentId);

        // Its officer has it on their own list, whatever unit the clerk works in.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(layout.ByA, Assert.Single((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items).IncidentId);
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);

        // Whose incident.write no longer reaches the report can neither correct nor answer it, so it is not on their list.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentWrite).ToList());
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
    }

    [Fact]
    public async Task A_supplement_is_owed_only_while_the_writers_records_write_reaches_its_report()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Supplement));
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Unit, Permissions.RecordsWrite);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new OpenIncidentCommand(layout.ByA));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, layout.ByA, "Follow-up", "Spoke to the witness again.", AsSupplement: true));
        Assert.Equal(layout.ByA, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).IncidentId);

        // Moved to Vice, and Officer A's grants on it gone: it is still theirs to read, but their records.write (unit) no
        // longer reaches it, so they could not submit it and it is not listed.
        AsAdminA();
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, layout.ByA, layout.Vice));
        await using (var db = CreateDb())
            await db.Set<RecordAccessGrant>().Where(g => g.RecordId == layout.ByA).ExecuteDeleteAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
    }

    [Fact]
    public async Task The_actions_a_screen_asks_for_follow_each_commands_scope()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.IncidentDelete, Permissions.IncidentArchive);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        var north = (await Send(new GetIncidentActionsQuery(layout.ByA)))!;
        var vice = (await Send(new GetIncidentActionsQuery(layout.ByA3)))!;

        Assert.True(north.Delete.Allowed);
        Assert.False(vice.Delete.Allowed);
        Assert.Equal("forbidden", vice.Delete.Code);
        Assert.Contains(Permissions.IncidentDelete, vice.Delete.Reason);
        // incident.write is still agency-wide: closing the Vice report is offered as before.
        Assert.Equal(north.Close.Allowed, vice.Close.Allowed);
    }

    [Fact]
    public async Task The_review_screen_offers_reopening_only_where_incident_reopen_reaches()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        foreach (var id in new[] { layout.ByA, layout.ByA3 })
        {
            await Send(new OpenIncidentCommand(id));
            await Send(new CloseIncidentCommand(id, Force: true));
        }
        // Each author asks for their report to be reopened.
        foreach (var (author, id) in new[] { (OfficerA, layout.ByA), (OfficerA3, layout.ByA3) })
        {
            ActAs(author, AgencyA, RoleNames.Officer);
            await Send(new RequestIncidentReopenCommand(id, "New evidence."));
        }
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.IncidentReopen);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        // Deciding is offered on their own unit's report only, as the decision commands are refused on the other.
        var north = (await Send(new GetIncidentReviewQuery(layout.ByA))).Actions;
        var vice = (await Send(new GetIncidentReviewQuery(layout.ByA3))).Actions;
        Assert.True(north.CanApproveReopenRequest);
        Assert.False(vice.CanApproveReopenRequest);
        Assert.False(vice.CanDeclineReopenRequest);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReopenIncidentCommand(layout.ByA3, "New evidence.")));
    }

    [Fact]
    public async Task The_deleted_list_shows_only_what_the_users_delete_permission_reaches()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new SoftDeleteIncidentCommand(layout.ByA));
        await Send(new SoftDeleteIncidentCommand(layout.ByA3));

        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.IncidentDelete);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        var deleted = (await Send(new GetDeletedIncidentsPageQuery(PageSize: 100))).Page.Items.Select(i => i.Id).ToList();

        Assert.Contains(layout.ByA, deleted);
        Assert.DoesNotContain(layout.ByA3, deleted);
    }

    [Fact]
    public async Task A_deleted_record_is_restored_by_a_delete_permission_whose_scope_covers_it()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new SoftDeleteIncidentCommand(layout.ByA));
        await Send(new SoftDeleteIncidentCommand(layout.ByA3));

        // The scope check finds a deleted record past the soft-delete filter, as the restore does (D30).
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.IncidentDelete);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new RestoreIncidentCommand(layout.ByA));
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RestoreIncidentCommand(layout.ByA3)));
        Assert.Contains(Permissions.IncidentDelete, refused.Message);
    }

    [Fact]
    public async Task A_supervisors_override_and_caseload_reach_only_as_far_as_case_supervise()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        var caseOnA = await OpenCaseAsync(layout.ByA, OfficerA2);
        var caseOnA3 = await OpenCaseAsync(layout.ByA3, OfficerA3);
        AsAdminA();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.CaseSupervise);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        // Not the investigator on either: a North supervisor works the North case, not the Vice one.
        await Send(new LogCaseActivityCommand(caseOnA, "WitnessInterview", TestAgencyTime.Now.AddHours(-1), "Spoke to the witness."));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new LogCaseActivityCommand(caseOnA3, "WitnessInterview", TestAgencyTime.Now.AddHours(-1), "Spoke to the witness.")));

        // The caseload lists every investigator; it counts only the cases the supervisor's case.supervise reaches.
        var caseload = await Send(new GetCaseloadQuery());
        Assert.Equal(1, caseload.Single(r => r.InvestigatorUserId == OfficerA2).Total);
        Assert.Equal(0, caseload.Single(r => r.InvestigatorUserId == OfficerA3).Total);
    }

    [Fact]
    public async Task Marking_a_record_needs_record_restrict_covering_it()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.RecordRestrict);
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);

        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, layout.ByA, RestrictionCategories.Sensitive, "Officer involved."));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, layout.ByA3, RestrictionCategories.Sensitive, "Officer involved.")));
        Assert.False((await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, layout.ByA3)))!.CanRestrict);
        Assert.True((await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, layout.ByA)))!.CanLift.Contains(RestrictionCategories.Sensitive));
    }

    [Fact]
    public async Task Why_a_record_is_marked_is_told_where_the_permission_that_opens_the_mark_reaches_the_record()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Supervisor, PermissionScope.Unit, Permissions.RestrictedSensitive);
        ActAs(AdminA, AgencyA, RoleNames.InternalAffairs);
        foreach (var marked in new[] { layout.ByA, layout.ByA3 })
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, marked, RestrictionCategories.Sensitive, "Names an informant."));
        await GrantAsync(layout.ByA3, SupervisorA, RecordAccessReason.Contributor);

        // North's supervisor opens North's marked records by their role, and Vice's only because they worked on it.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        var reached = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, layout.ByA)))!;
        Assert.Equal("Names an informant.", Assert.Single(reached.Ledger).Reason);
        Assert.Equal(AdminA, Assert.Single(reached.Users).UserId);
        Assert.False(reached.DetailsWithheld);
        Assert.Equal([RestrictionCategories.Sensitive], reached.OpensByRole);
        var tookPart = (await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.Incident, layout.ByA3)))!;
        Assert.Equal([RestrictionCategories.Sensitive], tookPart.Categories);
        Assert.Empty(tookPart.Ledger);
        Assert.Empty(tookPart.Users);
        Assert.True(tookPart.DetailsWithheld);
        Assert.False(tookPart.CanRestrict);
        Assert.Empty(tookPart.OpensByRole);
        Assert.False((await Send(new GetRecordRestrictionMarksQuery(RestrictableRecordTypes.Incident, layout.ByA3)))!.CanRestrict);
    }

    [Fact]
    public async Task An_arrests_photos_need_arrest_write_covering_the_arrest_as_well_as_records_write()
    {
        // records.write agency-wide and arrest.write at own scope: the photo commands' own permission passes the pipeline, and
        // the arrest's write permission, which they ask in the handler, must reach the arrest too (security review).
        await LayoutAsync();
        await UnitsOnAsync();
        await RoleHoldsAtAsync(RoleNames.Officer, PermissionScope.Own, Permissions.ArrestWrite);
        var mine = await ArrestByAsync(OfficerA);
        var theirs = await ArrestByAsync(OfficerA2);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, theirs, "booking.png", "image/png", png, MakePrimary: true)));
        Assert.Contains(Permissions.ArrestWrite, refused.Message);
        var photo = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, mine, "booking.png", "image/png", png, MakePrimary: true));

        // Their own photo, put on the other officer's arrest by someone who may, is not theirs to make primary or remove there.
        AsAdminA();
        var linked = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, theirs, "booking.png", "image/png", png));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetPrimaryMugshotCommand(linked, MugshotOwnerTypes.Arrest, theirs)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UnlinkMugshotFromOwnerCommand(linked, MugshotOwnerTypes.Arrest, theirs)));
        await Send(new UnlinkMugshotFromOwnerCommand(photo, MugshotOwnerTypes.Arrest, mine));
    }

    private async Task<Guid> ArrestByAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var nameId = (await Send(new GetNameByRecordNumberQuery((await Send(new CreateNameCommand(
            "Person", NextSurname(), "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber)))!.Id;
        var record = await Send(new CreateArrestCommand(nameId, TestAgencyTime.Now.AddHours(-1), []));
        AsAdminA();
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> CitationByAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var record = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        AsAdminA();
        await using var db = CreateDb();
        return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
    }

    private async Task<Guid> OpenCaseAsync(Guid incidentId, Guid investigator)
    {
        _cases.Add(OfficerA, AgencyA);
        _cases.Add(OfficerA2, AgencyA);
        _cases.Add(OfficerA3, AgencyA);
        AsAdminA();
        await Send(new OpenIncidentCommand(incidentId));
        Guid caseId;
        await using (var db = CreateDb())
            caseId = await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
        await Send(new AssignCaseCommand(caseId, investigator, null, "Assigned."));
        return caseId;
    }

    private async Task GrantAsync(Guid incidentId, Guid userId, RecordAccessReason reason)
    {
        await using var db = CreateDb();
        db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId, userId, reason, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private sealed class MemoryPhotos : IMugshotStorageService
    {
        private readonly Dictionary<string, byte[]> _files = [];

        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken)
        {
            var key = $"{jurisdictionId:N}/{mugshotId:N}{Path.GetExtension(fileName)}";
            _files[key] = content;
            return Task.FromResult(new MugshotStorageSaveResult(key, content.LongLength));
        }

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(_files.TryGetValue(storagePath, out var bytes) ? new MemoryStream(bytes) : null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken)
        {
            _files.Remove(storagePath);
            return Task.CompletedTask;
        }
    }

    private sealed class NoOneElse : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RecordAccess.For(agencyId, userId, static _ => false));
    }

    private sealed class CaseDirectory : ICaseAssigneeDirectory
    {
        private readonly HashSet<(Guid, Guid)> _holders = [];

        public void Add(Guid userId, Guid agencyId) => _holders.Add((userId, agencyId));

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_holders.Where(h => h.Item2 == agencyId)
                .Select(h => new CaseAssigneeDto(h.Item1, h.Item1.ToString(), RoleNames.Investigator)).ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_holders.Contains((userId, agencyId)));
    }
}
