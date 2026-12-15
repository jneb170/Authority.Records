using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, decision D9: a new incident, arrest or citation is stamped with its author's primary unit on the
/// agency-local creation date and the read model copies it; <see cref="SetRecordOwningUnitCommand"/> moves it, updates
/// the read model and audits the move on the record, and is refused without the record type's write permission, for a
/// unit that is inactive or another agency's, for a record the user cannot see, and while another user has it open.
/// </summary>
public sealed class OwningUnitTests : OrganizationHarness
{
    private async Task<(Guid Patrol, Guid Traffic)> PatrolAndTrafficAsync()
    {
        var patrol = await CreateUnitAsync("Patrol");
        var traffic = await CreateUnitAsync("Traffic");
        await AssignAsync(OfficerA, patrol, Today.AddDays(-10));
        return (patrol, traffic);
    }

    private async Task<Guid> CreateNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith", "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    /// <summary>Creates a record of <paramref name="recordType"/> through its command, as the current actor.</summary>
    private async Task<Guid> CreateRecordAsync(string recordType)
    {
        switch (recordType)
        {
            case InvolvementOwnerTypes.Incident:
                return (await CreateIncidentAsync()).Id;
            case InvolvementOwnerTypes.Arrest:
            {
                var record = await Send(new CreateArrestCommand(await CreateNameAsync(), TestAgencyTime.Now.AddHours(-1), []));
                await using var db = CreateDb();
                return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
            }
            default:
            {
                var record = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
                await using var db = CreateDb();
                return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
            }
        }
    }

    private async Task<(Guid? Record, Guid? ReadModel)> OwningUnitOfAsync(string recordType, Guid id)
    {
        await using var db = CreateDb();
        return recordType switch
        {
            InvolvementOwnerTypes.Incident => (
                await db.Incidents.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync(),
                await db.IncidentReadModels.Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync()),
            InvolvementOwnerTypes.Arrest => (
                await db.Arrests.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync(),
                await db.ArrestReadModels.Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync()),
            _ => (
                await db.Citations.IgnoreQueryFilters().Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync(),
                await db.CitationReadModels.Where(r => r.Id == id).Select(r => r.OwningUnitId).SingleAsync()),
        };
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task A_new_record_gets_its_authors_primary_unit_and_the_read_model_copies_it(string recordType)
    {
        var (patrol, _) = await PatrolAndTrafficAsync();

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var id = await CreateRecordAsync(recordType);

        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(recordType, id));
    }

    [Fact]
    public async Task An_author_with_no_primary_unit_today_leaves_the_record_with_none()
    {
        var (_, traffic) = await PatrolAndTrafficAsync();
        await AssignAsync(OfficerA2, traffic, Today.AddDays(-3), kind: AssignmentKind.Temporary); // temporary only
        await AssignAsync(OfficerA3, traffic, Today.AddDays(1));                                // starts tomorrow

        foreach (var author in new[] { OfficerA2, OfficerA3, SupervisorA })
        {
            ActAs(author, AgencyA, RoleNames.Officer);
            var incident = await CreateIncidentAsync();
            Assert.Equal(((Guid?)null, (Guid?)null), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));
        }
    }

    [Fact]
    public async Task The_stamp_is_set_once_and_a_later_transfer_of_the_author_does_not_move_the_record()
    {
        var (patrol, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();

        // The author moves to Traffic from today, then edits the report.
        var assignment = Assert.Single(await AdminQueryAssignmentsAsync(OfficerA));
        AsAdminA();
        await Send(new EndAssignmentCommand(assignment, Today.AddDays(-1)));
        await AssignAsync(OfficerA, traffic, Today);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = "Burglary, updated" })));

        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));

        // The next report is Traffic's.
        var next = await CreateIncidentAsync();
        Assert.Equal(traffic, (await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, next.Id)).Record);
    }

    private async Task<IReadOnlyList<Guid>> AdminQueryAssignmentsAsync(Guid userId)
    {
        AsAdminA();
        return (await Send(new Modules.Records.Application.Organization.Queries.GetUserAssignmentsQuery(userId))).Select(a => a.Id).ToList();
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task Moving_a_record_updates_it_and_its_read_model_and_is_audited_on_the_record(string recordType)
    {
        var (patrol, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var id = await CreateRecordAsync(recordType);

        // Moving a record is supervisory: records.route (D38), which the Officer role does not hold.
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(recordType, id, traffic));
        await Send(new SetRecordOwningUnitCommand(recordType, id, traffic)); // again: nothing changes

        Assert.Equal(((Guid?)traffic, (Guid?)traffic), await OwningUnitOfAsync(recordType, id));

        await using var db = CreateDb();
        var audit = Assert.Single(await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == id && a.ActionType == "OwningUnitChanged").ToListAsync());
        Assert.Equal((recordType, AgencyA, OfficerA), (audit.RecordType, audit.AgencyId!.Value, audit.UserId!.Value));
        Assert.EndsWith("moved from unit Patrol to unit Traffic.", audit.Message);
        Assert.NotEqual(patrol, traffic);
    }

    [Fact]
    public async Task A_read_model_rebuild_keeps_each_records_owning_unit()
    {
        var (patrol, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateRecordAsync(InvolvementOwnerTypes.Incident);
        var arrest = await CreateRecordAsync(InvolvementOwnerTypes.Arrest);
        var citation = await CreateRecordAsync(InvolvementOwnerTypes.Citation);
        // Moving a record is supervisory: records.route (D38), which the Officer role does not hold.
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Citation, citation, traffic));

        AsAdminA();
        await Send(new RebuildReadModelsCommand());

        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident));
        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(InvolvementOwnerTypes.Arrest, arrest));
        Assert.Equal(((Guid?)traffic, (Guid?)traffic), await OwningUnitOfAsync(InvolvementOwnerTypes.Citation, citation));
    }

    [Fact]
    public async Task Moving_a_report_to_another_unit_does_not_make_the_mover_one_of_its_authors()
    {
        // Re-routing is a supervisory act (report review, 1.1): a supervisor who moves a report may still approve it.
        var (_, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic));

        await using var db = CreateDb();
        Assert.Equal(((Guid?)traffic, (Guid?)traffic), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));
        Assert.False(await db.IncidentContributors.IgnoreQueryFilters()
            .AnyAsync(c => c.IncidentId == incident.Id && c.UserId == SupervisorA));
    }

    [Fact]
    public async Task A_record_with_no_unit_can_be_given_one_and_the_audit_says_so()
    {
        var (patrol, _) = await PatrolAndTrafficAsync();
        ActAs(OfficerA2, AgencyA, RoleNames.Officer); // unassigned
        var incident = await CreateIncidentAsync();

        // Moving a record is supervisory: records.route (D38), which the Officer role does not hold.
        ActAs(OfficerA2, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, patrol));

        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "OwningUnitChanged");
        Assert.Equal($"Incident {incident.RecordNumber} moved from no unit to unit Patrol.", audit.Message);
    }

    [Fact]
    public async Task Moving_needs_the_record_types_own_write_permission()
    {
        var (_, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        var arrest = await CreateRecordAsync(InvolvementOwnerTypes.Arrest);

        // records.route alone is not enough.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher), Permissions.RecordsRoute]);
        ActAs(OfficerA2, AgencyA, RoleNames.Dispatcher);
        Assert.True(CurrentUserHas(Permissions.RecordsRoute));
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic)));
        Assert.Contains(Permissions.IncidentWrite, refused.Message);

        // incident.write does not move an arrest.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.ArrestWrite)]);
        ActAs(OfficerA2, AgencyA, RoleNames.Supervisor);
        Assert.Contains(Permissions.ArrestWrite, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Arrest, arrest, traffic)))).Message);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic));

        // A role without records.route is refused before the handler runs: the Officer role, which writes every record type
        // (D38: moving a record is supervisory once scopes apply), as one that writes none.
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.False(CurrentUserHas(Permissions.RecordsRoute));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Arrest, arrest, traffic)));
        ActAs(OfficerA3, AgencyA, RoleNames.Analyst);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Arrest, arrest, traffic)));

        Assert.NotEqual(traffic, (await OwningUnitOfAsync(InvolvementOwnerTypes.Arrest, arrest)).Record);
    }

    [Fact]
    public async Task Moving_to_an_inactive_unit_or_another_agencys_unit_is_refused()
    {
        var (patrol, _) = await PatrolAndTrafficAsync();
        var retired = await CreateUnitAsync("Retired");
        AsAdminA();
        await Send(new DeactivateOrgUnitCommand(retired));
        var theirs = await CreateUnitAsync("Their patrol", agencyId: AgencyB);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        // Moving a record is supervisory: records.route (D38), which the Officer role does not hold.
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);

        Assert.Equal("Choose an active unit.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, retired)))).Message);
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, theirs)))).Message);
        Assert.Equal("Unit record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, Guid.NewGuid())))).Message);

        Assert.Equal(patrol, (await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id)).Record);
    }

    [Fact]
    public async Task A_record_the_user_cannot_see_cannot_be_moved()
    {
        var (_, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        var theirTraffic = await CreateUnitAsync("Traffic", agencyId: AgencyB);
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var theirs = await CreateIncidentAsync();

        // Another agency's record is not found, even with a unit of the user's own agency.
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);
        Assert.Equal("Incident record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, theirs.Id, traffic)))).Message);

        // A role stored with incident.write but not incident.read holds no incident.write (D34, 1.3 PR 6), so it may not
        // move one.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Records,
            [.. RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.IncidentRead)]);
        ActAs(OfficerA2, AgencyA, RoleNames.Records);
        Assert.Contains(Permissions.IncidentWrite, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic)))).Message);

        // With the incidents module switched off, nobody in the agency can move one.
        AsAdminA();
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Incidents, Enabled: false, ExpectedVersion: 0));
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);
        Assert.True(CurrentUserHas(Permissions.RecordsRoute));
        // Refused as the agency's choice, naming the module, as the request guard says it (roadmap 1.3).
        var off = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic)));
        Assert.Equal(ModuleCatalog.Incidents, off.Module.Key);

        Assert.NotEqual(traffic, (await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id)).Record);
        Assert.NotEqual(theirTraffic, (await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, theirs.Id)).Record);
    }

    [Fact]
    public async Task A_record_another_user_has_open_cannot_be_moved_but_its_holder_can_move_it()
    {
        var (patrol, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        var arrest = await CreateRecordAsync(InvolvementOwnerTypes.Arrest);

        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        await Send(new AcquireIncidentLockCommand(incident.Id));
        await Send(new AcquireArrestLockCommand(arrest));

        // Moving a record is supervisory: records.route (D38), which the Officer role does not hold.
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic)))).Code);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Arrest, arrest, traffic)))).Code);
        Assert.Equal(((Guid?)patrol, (Guid?)patrol), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));

        ActAs(OfficerA2, AgencyA, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, traffic));
        Assert.Equal(((Guid?)traffic, (Guid?)traffic), await OwningUnitOfAsync(InvolvementOwnerTypes.Incident, incident.Id));
    }

    [Fact]
    public async Task The_validator_names_the_record_types_it_accepts()
    {
        var (_, traffic) = await PatrolAndTrafficAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var incident = await CreateIncidentAsync();
        ActAs(OfficerA, AgencyA, RoleNames.Supervisor);

        var unknownType = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetRecordOwningUnitCommand("Case", incident.Id, traffic)));
        Assert.Contains(unknownType.Errors, e => e.PropertyName == nameof(SetRecordOwningUnitCommand.RecordType));
        var noUnit = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, incident.Id, Guid.Empty)));
        Assert.Contains(noUnit.Errors, e => e.PropertyName == nameof(SetRecordOwningUnitCommand.UnitId));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SetRecordOwningUnitCommand(InvolvementOwnerTypes.Incident, Guid.Empty, traffic)));
    }
}
