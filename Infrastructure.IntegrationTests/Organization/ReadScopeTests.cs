using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, PR 5 (first part): a role's read of incidents, arrests, citations and cases carries a scope, and the scope
/// joins the visibility rule. Own covers what the user wrote; assigned adds what they are the case's investigator or a task
/// assignee on; unit and division add what their units (or division) own, and what no unit owns (D9), but only once the
/// agency sets <c>OrganizationScope</c> to <c>Units</c> (D8); agency covers every record. Every role stored before scopes
/// holds agency scope (D24), so nobody's access changes until an agency narrows a role. Runs the real pipeline, roles,
/// structure and query filters on in-memory SQLite: opening by id (the aggregate's Visibility filter) and the list (the read
/// model's <c>WhereVisibleTo</c>) must agree.
/// </summary>
public sealed class ReadScopeTests : OrganizationHarness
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
        // A report's files (roadmap 1.8), held in memory.
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, Shared.Infrastructure.Attachments.NoAttachmentScanner>();
    }

    /// <summary>
    /// Patrol (a division) holds North and South; Investigations (a division) holds Vice. Officer A works North, A2 South,
    /// A3 Vice; the supervisor has no unit. One incident by each, the supervisor's owned by no unit.
    /// </summary>
    private sealed record Layout(Guid North, Guid South, Guid Vice, Guid ByA, Guid ByA2, Guid ByA3, Guid Unowned);

    private async Task<Layout> LayoutAsync()
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var north = await CreateUnitAsync("North", patrol);
        var south = await CreateUnitAsync("South", patrol);
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var vice = await CreateUnitAsync("Vice", investigations);
        await AssignAsync(OfficerA, north, Today.AddDays(-30));
        await AssignAsync(OfficerA2, south, Today.AddDays(-30));
        await AssignAsync(OfficerA3, vice, Today.AddDays(-30));

        await using (var db = CreateDb())
        {
            // Reports open without review here (report approval, 1.1, is on by default since #250).
            TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA);
            if (!await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields))
            {
                db.AgencyConfigurations.Add(new AgencyConfiguration(
                    JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
                await db.SaveChangesAsync();
            }
        }

        return new Layout(north, south, vice,
            await IncidentByAsync(OfficerA), await IncidentByAsync(OfficerA2), await IncidentByAsync(OfficerA3),
            await IncidentByAsync(SupervisorA, RoleNames.Supervisor));
    }

    private async Task<Guid> IncidentByAsync(Guid author, string role = RoleNames.Officer)
    {
        ActAs(author, AgencyA, role);
        var id = (await CreateIncidentAsync()).Id;
        AsAdminA();
        return id;
    }

    private async Task UnitsOnAsync()
    {
        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
    }

    /// <summary>The Officer role as stored, its reads at <paramref name="scope"/> and everything else as by default.</summary>
    private Task OfficerReadsAtAsync(PermissionScope scope, params string[] reads)
        => SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Select(p => reads.Contains(p) ? PermissionScopes.Grant(p, scope) : p).ToList());

    /// <summary>The incidents <paramref name="user"/> sees as an officer, by id and in the list, which must agree.</summary>
    private async Task<HashSet<Guid>> IncidentsSeenAsync(Guid user, Layout layout)
    {
        ActAs(user, AgencyA, RoleNames.Officer);
        var all = new[] { layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned };
        var byId = new HashSet<Guid>();
        foreach (var id in all)
            if (await Send(new GetIncidentByIdQuery(id)) is not null)
                byId.Add(id);
        var listed = (await Send(new GetIncidentsPageQuery(PageSize: 100))).Page.Items.Select(i => i.Id).Where(all.Contains).ToHashSet();
        Assert.Equal(byId.Order(), listed.Order());
        AsAdminA();
        return byId;
    }

    [Fact]
    public async Task A_role_stored_before_scopes_holds_every_permission_agency_wide_and_sees_what_it_saw()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();

        // Every role an agency edited before PR 5 is stored as bare permission names (D24): agency scope. One taken away, so
        // the row really holds a list rather than following the default.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationWrite)]);
        await using (var db = CreateDb())
        {
            var stored = (await db.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyA && r.RoleName == RoleNames.Officer)).Permissions;
            Assert.NotNull(stored);
            Assert.DoesNotContain(PermissionScopes.Separator, stored);
        }
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        foreach (var permission in RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationWrite))
            Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(permission));
        Assert.Null(CurrentUserScopeOf(Permissions.CitationWrite));
        Assert.Equal(4, (await IncidentsSeenAsync(OfficerA, layout)).Count);

        // And a role the agency never edited, kept on its legacy basis (1.3 PR 6, D26), holds every permission agency-wide, too.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        foreach (var permission in RolePermissions.For(RoleNames.Supervisor))
            Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(permission));
        Assert.Equal(4, (await Send(new GetIncidentsPageQuery(PageSize: 100))).Page.Items.Count(i =>
            i.Id == layout.ByA || i.Id == layout.ByA2 || i.Id == layout.ByA3 || i.Id == layout.Unowned));
    }

    [Theory]
    [InlineData(PermissionScope.Unit)]
    [InlineData(PermissionScope.Division)]
    public async Task Unit_and_division_scope_reach_agency_wide_until_the_agency_organises_access_by_unit(PermissionScope scope)
    {
        var layout = await LayoutAsync();
        await OfficerReadsAtAsync(scope, Permissions.IncidentRead);

        Assert.Equal(4, (await IncidentsSeenAsync(OfficerA, layout)).Count);
    }

    [Theory]
    [InlineData(PermissionScope.Agency, true, true, true, true)]
    [InlineData(PermissionScope.Division, true, true, false, true)]
    [InlineData(PermissionScope.Unit, true, false, false, true)]
    [InlineData(PermissionScope.Assigned, true, false, false, false)]
    [InlineData(PermissionScope.Own, true, false, false, false)]
    public async Task Each_scope_covers_what_the_spec_says_once_access_is_organised_by_unit(
        PermissionScope scope, bool own, bool sameDivision, bool otherDivision, bool unowned)
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerReadsAtAsync(scope, Permissions.IncidentRead);

        var seen = await IncidentsSeenAsync(OfficerA, layout);

        Assert.Equal(own, seen.Contains(layout.ByA));
        Assert.Equal(sameDivision, seen.Contains(layout.ByA2));
        Assert.Equal(otherDivision, seen.Contains(layout.ByA3));
        Assert.Equal(unowned, seen.Contains(layout.Unowned));
    }

    [Theory]
    [InlineData(PermissionScope.Assigned, true)]
    [InlineData(PermissionScope.Unit, true)]
    [InlineData(PermissionScope.Own, false)]
    public async Task Being_the_cases_investigator_brings_a_record_within_assigned_and_wider_scopes(PermissionScope scope, bool seen)
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerReadsAtAsync(scope, Permissions.IncidentRead);
        await GrantAsync(layout.ByA3, OfficerA, RecordAccessReason.Investigator);

        Assert.Equal(seen, (await IncidentsSeenAsync(OfficerA, layout)).Contains(layout.ByA3));
    }

    [Fact]
    public async Task A_contributor_is_not_assigned_for_a_scope()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerReadsAtAsync(PermissionScope.Assigned, Permissions.IncidentRead);
        await GrantAsync(layout.ByA3, OfficerA, RecordAccessReason.Contributor);

        Assert.DoesNotContain(layout.ByA3, await IncidentsSeenAsync(OfficerA, layout));
    }

    [Fact]
    public async Task A_record_outside_the_scope_is_not_found_by_number_either()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.IncidentRead);
        long number;
        await using (var db = CreateDb())
            number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA3).Select(i => i.RecordNumber).SingleAsync();

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(number)));
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(number)));
    }

    [Fact]
    public async Task A_user_moved_to_another_unit_sees_that_units_records_from_the_move()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.IncidentRead);
        Assert.DoesNotContain(layout.ByA3, await IncidentsSeenAsync(OfficerA, layout));

        // A temporary assignment to Vice from today: unit scope follows the user's units on the day.
        await AssignAsync(OfficerA, layout.Vice, Today, kind: AssignmentKind.Temporary);

        Assert.Contains(layout.ByA3, await IncidentsSeenAsync(OfficerA, layout));
    }

    [Fact]
    public async Task A_person_on_a_report_outside_the_scope_is_not_listed_on_the_name()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        var nameId = await NameOnAsync(layout.ByA3);
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.IncidentRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.DoesNotContain(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)), i => i.OwnerId == layout.ByA3);
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.Contains(await Send(new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId)), i => i.OwnerId == layout.ByA3);
    }

    /// <summary>Roadmap 1.8, D10: a report's files follow the report's read scope, by the record and by the file's own id.</summary>
    [Fact]
    public async Task A_reports_files_are_not_found_outside_the_users_unit_read_scope()
    {
        var layout = await LayoutAsync();
        await using var uploads = new TestUploads();
        AsAdminA();
        var file = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, layout.ByA3,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Front door"));
        await UnitsOnAsync();
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.IncidentRead);

        // Officer A works North; the report is Vice's.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal("Incident record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Incident, layout.ByA3)))).Message);
        Assert.Equal("Attachment not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetAttachmentQuery(file.Id)))).Message);
        Assert.Equal("Attachment not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetAttachmentContentQuery(file.Id)))).Message);
        Assert.Equal("Attachment not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new DownloadAttachmentCommand(file.Id)))).Message);
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.Equal(file.Id, Assert.Single((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Incident, layout.ByA3))).Items).Id);
        AsAdminA();
    }

    [Fact]
    public async Task An_arrest_read_at_unit_scope_shows_only_the_units_arrests_and_the_unowned()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        var byA = await ArrestByAsync(OfficerA);
        var byA3 = await ArrestByAsync(OfficerA3);
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.ArrestRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetArrestByIdQuery(byA)));
        Assert.Null(await Send(new GetArrestByIdQuery(byA3)));
        var listed = (await Send(new GetArrestsPageQuery(PageSize: 100))).Items.Select(a => a.Id).ToList();
        Assert.Contains(byA, listed);
        Assert.DoesNotContain(byA3, listed);

        // Incidents are still read agency-wide: the scope is the arrest read's alone.
        Assert.Equal(4, (await IncidentsSeenAsync(OfficerA, layout)).Count);
    }

    [Fact]
    public async Task A_case_needs_its_incident_within_the_incident_scope_and_itself_within_the_case_scope()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        var caseOnA3 = await OpenCaseAsync(layout.ByA3);
        var caseOnA = await OpenCaseAsync(layout.ByA);

        // Incidents at unit scope: the case on a Vice incident goes with its incident.
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.IncidentRead);
        Assert.Equal([caseOnA], await CasesSeenAsync(OfficerA, caseOnA, caseOnA3));

        // Cases at unit scope, incidents agency-wide: an unassigned case is its incident's unit's; one assigned to a unit is
        // that unit's, whatever its incident's.
        await OfficerReadsAtAsync(PermissionScope.Unit, Permissions.CaseRead);
        Assert.Equal([caseOnA], await CasesSeenAsync(OfficerA, caseOnA, caseOnA3));
        Assert.Equal([caseOnA3], await CasesSeenAsync(OfficerA3, caseOnA, caseOnA3));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new AssignCaseCommand(caseOnA, OfficerA2, layout.Vice, "Vice takes it"));
        // Officer A2 (South) is the investigator now: assigned is within unit scope.
        Assert.Equal([caseOnA], await CasesSeenAsync(OfficerA2, caseOnA, caseOnA3));
        Assert.Equal(new[] { caseOnA, caseOnA3 }.Order(), (await CasesSeenAsync(OfficerA3, caseOnA, caseOnA3)).Order());
        // Officer A wrote the case's incident: their own, so within unit scope wherever the case was sent.
        Assert.Equal([caseOnA], await CasesSeenAsync(OfficerA, caseOnA, caseOnA3));
    }

    private async Task<List<Guid>> CasesSeenAsync(Guid user, params Guid[] caseIds)
    {
        ActAs(user, AgencyA, RoleNames.Officer);
        var byId = new List<Guid>();
        foreach (var id in caseIds)
            if (await Send(new GetCaseByIdQuery(id)) is not null)
                byId.Add(id);
        var listed = (await Send(new GetCasesQuery(CaseQueue.All))).Select(c => c.Id).Where(caseIds.Contains).ToList();
        Assert.Equal(byId.Order(), listed.Order());
        AsAdminA();
        return byId;
    }

    private async Task<Guid> OpenCaseAsync(Guid incidentId)
    {
        _cases.Add(OfficerA, AgencyA);
        _cases.Add(OfficerA2, AgencyA);
        _cases.Add(OfficerA3, AgencyA);
        AsAdminA();
        await Send(new OpenIncidentCommand(incidentId));
        await using var db = CreateDb();
        return await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
    }

    /// <summary>Roadmap 1.17 PR 3: a contact's read is scoped as a report's is.</summary>
    [Theory]
    [InlineData(PermissionScope.Agency, true, true, true, true)]
    [InlineData(PermissionScope.Division, true, true, false, true)]
    [InlineData(PermissionScope.Unit, true, false, false, true)]
    [InlineData(PermissionScope.Assigned, true, false, false, false)]
    [InlineData(PermissionScope.Own, true, false, false, false)]
    public async Task Each_scope_covers_field_contacts_as_it_covers_reports(
        PermissionScope scope, bool own, bool sameDivision, bool otherDivision, bool unowned)
    {
        await LayoutAsync();
        await UnitsOnAsync();
        var byA = await ContactByAsync(OfficerA);
        var byA2 = await ContactByAsync(OfficerA2);
        var byA3 = await ContactByAsync(OfficerA3);
        var noUnit = await ContactByAsync(SupervisorA, RoleNames.Supervisor);
        await OfficerReadsAtAsync(scope, Permissions.FieldContactRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await using var db = CreateDb();
        var expected = new[] { (byA, own), (byA2, sameDivision), (byA3, otherDivision), (noUnit, unowned) }.Where(c => c.Item2).Select(c => c.Item1).Order();
        Assert.Equal(expected, (await db.FieldContacts.Select(c => c.Id).ToListAsync()).Order());
        Assert.Equal(expected, (await db.FieldContactReadModels.WhereVisibleTo(db.Access).Select(c => c.Id).ToListAsync()).Order());
    }

    private async Task<Guid> ContactByAsync(Guid author, string role = RoleNames.Officer)
    {
        ActAs(author, AgencyA, role);
        await using var db = CreateDb();
        var place = new LocationFactory().Create(JurisdictionId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin", streetNumber: "100");
        db.Locations.Add(place);
        await db.SaveChangesAsync();
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place.Id, author, TestFieldContacts.Unidentified(30, 40));
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        AsAdminA();
        return contact.Id;
    }

    private async Task<Guid> ArrestByAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var nameId = await NewNameAsync();
        var record = await Send(new CreateArrestCommand(nameId, TestAgencyTime.Now.AddHours(-1), []));
        AsAdminA();
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> NewNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith" + Guid.NewGuid().ToString("N")[..6], "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    private async Task<Guid> NameOnAsync(Guid incidentId)
    {
        AsAdminA();
        var nameId = await NewNameAsync();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.NameInvolvementRole));
        Guid roleId;
        await using (var db = CreateDb())
            roleId = await db.PicklistItems
                .Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Witness")
                .Select(p => p.Id).SingleAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        return nameId;
    }

    private async Task GrantAsync(Guid incidentId, Guid userId, RecordAccessReason reason)
    {
        await using var db = CreateDb();
        db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, incidentId, userId, reason, DateTime.UtcNow));
        await db.SaveChangesAsync();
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
