using System.Text.Json;
using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The three one-time start-up steps of the default role set (roadmap 1.3 PR 6), on SQLite and on a real PostgreSQL, with the
/// production row MAC interceptor and key ring:
/// <list type="bullet">
/// <item><see cref="LegacyRoleBasis"/> keeps each agency with data on the access it had (D26), and a records database empty at
/// the start gets the new defaults;</item>
/// <item><see cref="EditedRoleDefaultsGrant"/> gives edited roles what their defaults gained (the owner's rulings of 6 December
/// 2026);</item>
/// <item><see cref="StrayContributorGrantCleanup"/> ends the contributor grants nothing recorded explains (#512, #513);</item>
/// <item>and, of the same kind, <see cref="EditedRoleEvidenceGrant"/> (roadmap 1.11 PR 2) and <see cref="EditedRoleInterfaceGrant"/>
/// (roadmap 1G.0 PR 1) give edited roles the evidence and interface permissions nobody could otherwise give them, and
/// <see cref="EditedRoleFieldContactGrant"/> (roadmap 1.17 PR 2) the field contact ones as their defaults hold them; <see cref="EditedAdminGeofileGrant"/> (roadmap 1.12 PR 5a)
/// gives edited Admin roles the geofile one.</item>
/// </list>
/// Each writes its change rows through the application, MAC'd and sealed without a break, and runs once.
/// </summary>
public sealed class DefaultRoleSetStepsTests
{
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();

    // ---- The legacy basis (D26) ----

    [Fact]
    public async Task On_SQLite_existing_agencies_keep_their_roles_on_the_legacy_basis_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await KeepsExistingAgenciesOnTheLegacyBasisAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_existing_agencies_keep_their_roles_on_the_legacy_basis_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await KeepsExistingAgenciesOnTheLegacyBasisAsync(h);
    }

    private static async Task KeepsExistingAgenciesOnTheLegacyBasisAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();

        // Agency A edited its Officer role before PR 6 (taking arrest.write off the default of the time) and has no other
        // data; agency B has only a reset Command role (a row that follows the default); agency C, in another jurisdiction,
        // has only a module switched off; agency D has nothing in this database.
        var agencyA = Guid.NewGuid();
        var editedOfficer = await EditAsync(h, jurisdiction, agencyA, RoleNames.Officer,
            RolePermissions.Legacy(RoleNames.Officer).Where(p => p != Permissions.ArrestWrite), RolePermissions.Legacy(RoleNames.Officer).ToArray());
        var agencyB = Guid.NewGuid();
        var resetCommand = await EditAsync(h, jurisdiction, agencyB, RoleNames.Command, ["audit.read", "incident.read"],
            RolePermissions.Legacy(RoleNames.Command).ToArray());
        await EditAsync(h, jurisdiction, agencyB, RoleNames.Command, RolePermissions.Legacy(RoleNames.Command), RolePermissions.Legacy(RoleNames.Command).ToArray());
        var agencyC = Guid.NewGuid();
        await using (var scope = h.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(OtherJurisdiction);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var module = AgencyModule.Create(OtherJurisdiction, agencyC, ModuleCatalog.Reports);
            module.SetEnabled(false);
            db.AgencyModules.Add(module);
            await db.SaveChangesAsync();
        }
        var agencyD = Guid.NewGuid();

        var before = await RolesAsync(h);
        Assert.Null(before.Single(r => r.Id == resetCommand).Permissions);

        var log = await RunAsync(h, (s, l) => LegacyRoleBasis.RunAsync(s, l, recordsDatabaseEmpty: false));
        Assert.Single(log.Warnings, w => w.Contains("legacy basis"));

        var after = await RolesAsync(h);
        // A: the edited Officer keeps its own list; the seven others get rows on the legacy basis.
        Assert.Equal(before.Single(r => r.Id == editedOfficer).Permissions, after.Single(r => r.Id == editedOfficer).Permissions);
        Assert.Null(after.Single(r => r.Id == editedOfficer).Basis);
        Assert.Equal(
            RoleNames.BeforeDefaultRoleSet.Where(r => r != RoleNames.Officer).Order(StringComparer.Ordinal),
            after.Where(r => r.AgencyId == agencyA && r.IsLegacy).Select(r => r.RoleName).Order(StringComparer.Ordinal));
        // B: its existing reset row is kept on it, and the other seven get rows; C, in its own jurisdiction, all eight.
        Assert.True(after.Single(r => r.Id == resetCommand).IsLegacy);
        Assert.Equal(8, after.Count(r => r.AgencyId == agencyB && r.IsLegacy));
        Assert.Equal(8, after.Count(r => r.AgencyId == agencyC && r.IsLegacy && r.JurisdictionId == OtherJurisdiction));
        // D has no data here: nothing, so it follows the new defaults.
        Assert.DoesNotContain(after, r => r.AgencyId == agencyD);
        // No new role is kept on a legacy basis, and no list is stored.
        Assert.DoesNotContain(after, r => r.IsLegacy && !RoleNames.BeforeDefaultRoleSet.Contains(r.RoleName));
        Assert.All(after.Where(r => r.IsLegacy), r => Assert.Null(r.Permissions));

        // What a legacy role holds: the frozen set at agency scope together with today's default.
        var legacyOfficer = after.Single(r => r.AgencyId == agencyB && r.RoleName == RoleNames.Officer);
        var held = RoleGrants.Held(legacyOfficer);
        Assert.Equal(PermissionScope.Agency, held[Permissions.IncidentWrite]);
        Assert.Equal(PermissionScope.Agency, held[Permissions.CaseWork]);
        var legacySupervisor = after.Single(r => r.AgencyId == agencyB && r.RoleName == RoleNames.Supervisor);
        Assert.Contains(Permissions.CaseSupervise, RoleGrants.Held(legacySupervisor).Keys);
        var legacyDispatcher = after.Single(r => r.AgencyId == agencyB && r.RoleName == RoleNames.Dispatcher);
        Assert.Contains(Permissions.IncidentRead, RoleGrants.Held(legacyDispatcher).Keys);

        // One change row per role kept, by the system, in its agency and jurisdiction, naming what it keeps beyond the default.
        var rows = await RowsAsync(h, "AgencyRoleKeptOnLegacyBasisDomainEvent");
        Assert.Equal(after.Count(r => r.IsLegacy), rows.Count);
        var officerRow = rows.Single(a => a.AggregateId == legacyOfficer.Id);
        Assert.Equal(agencyB, officerRow.AgencyId);
        Assert.Equal(jurisdiction, officerRow.JurisdictionId);
        Assert.Null(officerRow.UserId);
        Assert.Equal(AuditCategories.Change, officerRow.Category);
        Assert.Equal("KeptOnLegacyBasis", officerRow.ActionType);
        Assert.NotNull(officerRow.RowMac);
        Assert.Contains("incident.write", officerRow.Message);
        using (var payload = JsonDocument.Parse(officerRow.Payload))
            Assert.Contains("incident.write", payload.RootElement.GetProperty("Kept").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(OtherJurisdiction, rows.First(a => a.AgencyId == agencyC).JurisdictionId);

        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: run again, nothing more.
        await RunAsync(h, (s, l) => LegacyRoleBasis.RunAsync(s, l, recordsDatabaseEmpty: false));
        Assert.Equal(rows.Count, (await RowsAsync(h, "AgencyRoleKeptOnLegacyBasisDomainEvent")).Count);

        // A reset puts the legacy role on the new default, recorded as a change that removes what it kept.
        await EditAsync(h, jurisdiction, agencyB, RoleNames.Officer, RoleGrants.StoredDefaults(RoleNames.Officer));
        var reset = (await RolesAsync(h)).Single(r => r.Id == legacyOfficer.Id);
        Assert.False(reset.IsLegacy);
        Assert.Null(reset.Permissions);
        Assert.Equal(PermissionScope.Own, RoleGrants.Held(reset)[Permissions.IncidentWrite]);
        var resetRow = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Single(a => a.AggregateId == legacyOfficer.Id);
        Assert.Contains("incident.write", resetRow.Message);
        Assert.EndsWith("It now follows the default.", resetRow.Message);
    }

    [Fact]
    public async Task A_records_database_empty_at_the_start_keeps_nothing_and_only_marks_the_step_done()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync(recordsDatabaseEmpty: true);
        // Whatever start-up wrote before the step, an empty database at the start has no agency to keep.
        await EditAsync(h, AuditIntegrityHarness.Jurisdiction, Guid.NewGuid(), RoleNames.Officer, ["incident.read"]);

        await RunAsync(h, (s, l) => LegacyRoleBasis.RunAsync(s, l, recordsDatabaseEmpty: true));

        await using var db = h.RawRecords();
        Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == LegacyRoleBasis.StepKey));
        Assert.False(await db.AgencyRoles.IgnoreQueryFilters().AnyAsync(r => r.Basis != null));
    }

    // ---- Edited roles ----

    [Fact]
    public async Task On_SQLite_edited_roles_gain_what_their_defaults_gained_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsEditedRolesAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_gain_what_their_defaults_gained_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsEditedRolesAsync(h);
    }

    /// <summary>A default of long ago, holding none of the permissions the step gives, so an edit against it removes none.</summary>
    private static readonly string[] Before = ["incident.read"];

    private static async Task GrantsEditedRolesAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before the permissions existed (lists of the time, as the Roles page stored them).
        var command = await EditAsync(h, jurisdiction, agency, RoleNames.Command, ["audit.read", "incident.read", "restricted.juvenile"], Before);
        var supervisor = await EditAsync(h, jurisdiction, agency, RoleNames.Supervisor, ["incident.read", "incident.write@unit", "records.read", "records.write"], Before);
        var admin = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Admin, ["admin.roles", "admin.users", "records.read", "records.write"], Before);
        var records = await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["incident.read", "records.read", "records.write"], Before);
        // Without records.write: no records.route.
        var supervisorReadOnly = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Supervisor, ["incident.read", "records.read"], Before);
        // Stripped of records.route on the Roles page: left without it.
        var strippedAgency = Guid.NewGuid();
        var stripped = await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Records, ["incident.read", "records.read", "records.route", "records.write"], Before);
        await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Records, ["incident.read", "records.read", "records.write"], Before);
        // Officer and Investigator get nothing: routing is supervisory (D38).
        var officer = await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "records.read", "records.write"], Before);

        var before = await RolesAsync(h);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        var log = await RunAsync(h, EditedRoleDefaultsGrant.RunAsync);
        Assert.Single(log.Warnings, w => w.Contains(strippedAgency.ToString()) && w.Contains("took it off"));

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal("audit.read incident.read restricted.internal restricted.juvenile", after[command]);
        Assert.Equal("incident.read incident.write@unit record.restrict@unit records.read records.route@unit records.write", after[supervisor]);
        Assert.Equal("admin.roles admin.users records.read records.route records.write", after[admin]);
        Assert.Equal("incident.read records.read records.route records.write", after[records]);
        Assert.Equal("incident.read record.restrict@unit records.read", after[supervisorReadOnly]);
        Assert.Equal(before.Single(r => r.Id == stripped).Permissions, after[stripped]);
        Assert.Equal(before.Single(r => r.Id == officer).Permissions, after[officer]);

        // One change row by the system for each role changed, MAC'd.
        var added = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore).ToList();
        Assert.Equal(new[] { command, supervisor, admin, records, supervisorReadOnly }.Order(), added.Select(a => a.AggregateId).Order());
        Assert.All(added, a =>
        {
            Assert.Null(a.UserId);
            Assert.NotNull(a.RowMac);
            Assert.Contains("added ", a.Message);
        });
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once.
        await RunAsync(h, EditedRoleDefaultsGrant.RunAsync);
        Assert.Equal(rowsBefore + 5, (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count);
    }

    // ---- nibrs.submit for edited records roles (roadmap 1.15) ----

    [Fact]
    public async Task On_SQLite_edited_records_roles_gain_nibrs_submit_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsNibrsSubmitAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_records_roles_gain_nibrs_submit_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsNibrsSubmitAsync(h);
    }

    private static async Task GrantsNibrsSubmitAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before 1.15 (lists of the time): the Records and records supervisor roles that report NIBRS get it.
        var records = await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["incident.read", "nibrs.report", "records.read"], Before);
        var recordsSupervisor = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.RecordsSupervisor,
            ["incident.read", "nibrs.report", "records.read"], Before);
        // A records role the agency took NIBRS reporting off gets nothing; nor does any other role.
        var noNibrs = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Records, ["incident.read", "records.read"], Before);
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "admin.users", "nibrs.report"], Before);
        // One holding nibrs.report only for its unit is not given agency-wide nibrs.submit: a warning names it.
        var narrowedAgency = Guid.NewGuid();
        var narrowed = await EditAsync(h, jurisdiction, narrowedAgency, RoleNames.Records, ["incident.read", "nibrs.report@unit", "records.read"], Before);
        // Taken off on the Roles page: left without it.
        var strippedAgency = Guid.NewGuid();
        var stripped = await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Records, ["incident.read", "nibrs.report", "nibrs.submit"], Before);
        await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Records, ["incident.read", "nibrs.report"], Before);

        var before = await RolesAsync(h);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        var log = await RunAsync(h, EditedRecordsRoleNibrsSubmitGrant.RunAsync);
        Assert.Single(log.Warnings, w => w.Contains(strippedAgency.ToString()) && w.Contains("took it off"));
        Assert.Single(log.Warnings, w => w.Contains(narrowedAgency.ToString()) && w.Contains("narrower scope"));

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal("incident.read nibrs.report nibrs.submit records.read", after[records]);
        Assert.Equal("incident.read nibrs.report nibrs.submit records.read", after[recordsSupervisor]);
        foreach (var unchanged in new[] { noNibrs, admin, stripped, narrowed })
            Assert.Equal(before.Single(r => r.Id == unchanged).Permissions, after[unchanged]);

        // One change row by the system for each role changed, MAC'd and sealed without a break.
        var added = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore).ToList();
        Assert.Equal(new[] { records, recordsSupervisor }.Order(), added.Select(a => a.AggregateId).Order());
        Assert.All(added, a =>
        {
            Assert.Null(a.UserId);
            Assert.NotNull(a.RowMac);
            Assert.Contains("nibrs.submit", a.Message);
        });
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: a role the agency strips of it afterwards keeps it off.
        await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["incident.read", "nibrs.report", "records.read"]);
        await RunAsync(h, EditedRecordsRoleNibrsSubmitGrant.RunAsync);
        Assert.Equal("incident.read nibrs.report records.read", (await RolesAsync(h)).Single(r => r.Id == records).Permissions);
    }

    // ---- Evidence permissions for edited roles (roadmap 1.11 PR 2) ----

    [Fact]
    public async Task On_SQLite_edited_roles_gain_the_evidence_permissions_nobody_could_give_them_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsEvidenceToEditedRolesAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_gain_the_evidence_permissions_nobody_could_give_them_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsEvidenceToEditedRolesAsync(h);
    }

    private static async Task GrantsEvidenceToEditedRolesAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before the evidence permissions existed.
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "admin.users", "incident.read"], Before);
        var technician = await EditAsync(h, jurisdiction, agency, RoleNames.EvidenceTechnician, ["incident.read", "reports.run"], Before);
        var supervisor = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Supervisor, ["incident.read", "incident.write@unit"], Before);
        var command = await EditAsync(h, jurisdiction, agency, RoleNames.Command, ["audit.read", "incident.read"], Before);
        var recordsSupervisor = await EditAsync(h, jurisdiction, agency, RoleNames.RecordsSupervisor, ["incident.read", "records.read"], Before);
        // What their defaults gained is not restricted access, so the administrator can add it: nothing for them.
        var officer = await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "incident.write@own"], Before);
        var auditor = await EditAsync(h, jurisdiction, agency, RoleNames.Auditor, ["audit.read"], Before);
        // Already holding one of them at a narrower scope: kept as it is.
        var holding = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin, ["admin.roles", "admin.users", "evidence.read@unit"], Before);
        // A Command role that manages users is not given disposal approval (D23 keeps the two apart), though it gets the rest.
        var chiefAgency = Guid.NewGuid();
        var chief = await EditAsync(h, jurisdiction, chiefAgency, RoleNames.Command, ["admin.users", "audit.read", "incident.read"], Before);

        var before = await RolesAsync(h);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        var log = await RunAsync(h, EditedRoleEvidenceGrant.RunAsync);

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal("admin.roles admin.users evidence.audit evidence.intake evidence.manage evidence.read incident.read", after[admin]);
        Assert.Equal("evidence.custody evidence.read incident.read reports.run", after[technician]);
        Assert.Equal("evidence.approve-disposition evidence.hold evidence.read incident.read incident.write@unit", after[supervisor]);
        Assert.Equal("audit.read evidence.approve-disposition evidence.hold evidence.read incident.read", after[command]);
        Assert.Equal("evidence.approve-disposition evidence.hold evidence.read incident.read records.read", after[recordsSupervisor]);
        Assert.Equal("admin.roles admin.users evidence.audit evidence.intake evidence.manage evidence.read@unit", after[holding]);
        Assert.Equal("admin.users audit.read evidence.hold evidence.read incident.read", after[chief]);
        Assert.Single(log.Warnings, w => w.Contains(chiefAgency.ToString()) && w.Contains("evidence.approve-disposition")
                                         && w.Contains("admin.users") && w.Contains("kept apart"));
        Assert.Equal(before.Single(r => r.Id == officer).Permissions, after[officer]);
        Assert.Equal(before.Single(r => r.Id == auditor).Permissions, after[auditor]);

        // One change row by the system for each role changed, MAC'd, and the chains seal without a break.
        var added = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore).ToList();
        Assert.Equal(new[] { admin, technician, supervisor, command, recordsSupervisor, holding, chief }.Order(), added.Select(a => a.AggregateId).Order());
        Assert.All(added, a =>
        {
            Assert.Null(a.UserId);
            Assert.NotNull(a.RowMac);
            Assert.Contains("added ", a.Message);
        });
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: a role stripped of one afterwards keeps it off.
        await EditAsync(h, jurisdiction, agency, RoleNames.EvidenceTechnician, ["evidence.read", "incident.read", "reports.run"]);
        var rowsNow = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        await RunAsync(h, EditedRoleEvidenceGrant.RunAsync);
        Assert.Equal(rowsNow, (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count);
        Assert.Equal("evidence.read incident.read reports.run", (await RolesAsync(h)).Single(r => r.Id == technician).Permissions);
    }

    // ---- Interface permissions for edited roles (roadmap 1G.0 PR 1) ----

    [Fact]
    public async Task On_SQLite_edited_roles_gain_the_interface_permissions_nobody_could_give_them_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsInterfacesToEditedRolesAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_gain_the_interface_permissions_nobody_could_give_them_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsInterfacesToEditedRolesAsync(h);
    }

    private static async Task GrantsInterfacesToEditedRolesAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before the interface permissions existed.
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "admin.users", "incident.read"], Before);
        var records = await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["incident.read", "records.read"], Before);
        var investigator = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Investigator, ["case.work", "incident.read"], Before);
        // What their defaults gained is not restricted access, so the administrator accepts it (1.3R, R9): nothing for them.
        var officer = await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "incident.write@own"], Before);
        var auditor = await EditAsync(h, jurisdiction, agency, RoleNames.Auditor, ["audit.read"], Before);
        var command = await EditAsync(h, jurisdiction, agency, RoleNames.Command, ["audit.read", "incident.read"], Before);
        // Already holding call.read: kept as it is, and only the remarks added.
        var holding = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Supervisor, ["call.read", "incident.read"], Before);
        // A Records supervisor role that manages users gets call.read but not the remarks: restricted access is kept apart.
        var usersAgency = Guid.NewGuid();
        var managesUsers = await EditAsync(h, jurisdiction, usersAgency, RoleNames.RecordsSupervisor, ["admin.users", "incident.read"], Before);
        // An agency that enforces "User administration and restricted access" gives the remarks on its Roles page, which checks
        // each holder's other roles: the step gives call.read only.
        var enforcingAgency = Guid.NewGuid();
        await SetAsync(h, jurisdiction, enforcingAgency, ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.Enforce);
        var enforced = await EditAsync(h, jurisdiction, enforcingAgency, RoleNames.Records, ["incident.read", "records.read"], Before);

        var before = await RolesAsync(h);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        var log = await RunAsync(h, EditedRoleInterfaceGrant.RunAsync);

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal(
            "admin.roles admin.users call.read incident.read interface.activate interface.audit interface.configure interface.content "
            + "interface.keys interface.read interface.replay interface.review",
            after[admin]);
        Assert.Equal("call.read call.remarks incident.read records.read", after[records]);
        Assert.Equal("call.read call.remarks case.work incident.read", after[investigator]);
        Assert.Equal("call.read call.remarks incident.read", after[holding]);
        Assert.Equal("admin.users call.read incident.read", after[managesUsers]);
        Assert.Single(log.Warnings, w => w.Contains(usersAgency.ToString()) && w.Contains("call.remarks")
                                         && w.Contains("admin.users") && w.Contains("kept apart"));
        Assert.Equal("call.read incident.read records.read", after[enforced]);
        Assert.Single(log.Warnings, w => w.Contains(enforcingAgency.ToString()) && w.Contains("call.remarks") && w.Contains("enforces"));
        foreach (var untouched in new[] { officer, auditor, command })
            Assert.Equal(before.Single(r => r.Id == untouched).Permissions, after[untouched]);
        // Every permission an edited Admin role is given is one its default holds, and none is restricted access.
        Assert.All(EditedRoleInterfaceGrant.Grants.Where(g => g.Role == RoleNames.Admin),
            g => Assert.Contains(g.Permission, RolePermissions.For(RoleNames.Admin)));
        Assert.All(EditedRoleInterfaceGrant.Grants, g => Assert.Contains(g.Permission, RolePermissions.For(g.Role)));

        // One change row by the system for each role changed, MAC'd, and the chains seal without a break.
        var added = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore).ToList();
        Assert.Equal(new[] { admin, records, investigator, holding, managesUsers, enforced }.Order(), added.Select(a => a.AggregateId).Order());
        Assert.All(added, a =>
        {
            Assert.Null(a.UserId);
            Assert.NotNull(a.RowMac);
            Assert.Contains("added ", a.Message);
        });
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: a role stripped of one afterwards keeps it off.
        await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["call.read", "incident.read", "records.read"]);
        var rowsNow = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        await RunAsync(h, EditedRoleInterfaceGrant.RunAsync);
        Assert.Equal(rowsNow, (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count);
        Assert.Equal("call.read incident.read records.read", (await RolesAsync(h)).Single(r => r.Id == records).Permissions);
    }

    // ---- State and national lookups for edited roles (roadmap 1G.1 PR 18a) ----

    [Fact]
    public async Task On_SQLite_edited_roles_gain_the_lookup_permissions_nobody_could_give_them_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsLookupsToEditedRolesAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_gain_the_lookup_permissions_nobody_could_give_them_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsLookupsToEditedRolesAsync(h);
    }

    private static async Task GrantsLookupsToEditedRolesAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before the lookup permissions existed.
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "admin.users", "incident.read"], Before);
        var officer = await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "incident.write@own"], Before);
        var dispatcher = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Dispatcher, ["call.read"], Before);
        var supervisor = await EditAsync(h, jurisdiction, agency, RoleNames.RecordsSupervisor, ["incident.read", "records.read"], Before);
        var auditor = await EditAsync(h, jurisdiction, agency, RoleNames.Auditor, ["audit.read"], Before);
        var analyst = await EditAsync(h, jurisdiction, agency, RoleNames.Analyst, ["incident.read", "records.read"], Before);
        // A role that manages users gets the settings and none of the rest: restricted access is kept apart.
        var usersAgency = Guid.NewGuid();
        var managesUsers = await EditAsync(h, jurisdiction, usersAgency, RoleNames.RecordsSupervisor, ["admin.users", "incident.read"], Before);
        // An agency that enforces the pair gives them on its Roles page.
        var enforcingAgency = Guid.NewGuid();
        await SetAsync(h, jurisdiction, enforcingAgency, ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.Enforce);
        var enforced = await EditAsync(h, jurisdiction, enforcingAgency, RoleNames.Officer, ["incident.read", "records.read"], Before);

        var log = await RunAsync(h, EditedRoleLookupGrant.RunAsync);

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal("admin.roles admin.users incident.read lookup.configure", after[admin]);
        Assert.Equal("incident.read incident.write@own lookup.answers lookup.file lookup.run", after[officer]);
        Assert.Equal("call.read lookup.run", after[dispatcher]);
        Assert.Equal("incident.read lookup.answers lookup.audit lookup.configure lookup.disseminate lookup.file lookup.operators lookup.run records.read", after[supervisor]);
        Assert.Equal("audit.read lookup.audit", after[auditor]);
        Assert.Equal("incident.read records.read", after[analyst]);
        Assert.Equal("admin.users incident.read lookup.configure", after[managesUsers]);
        Assert.Equal("incident.read records.read", after[enforced]);
        Assert.Contains(log.Warnings, w => w.Contains(usersAgency.ToString()) && w.Contains("lookup.operators") && w.Contains("kept apart"));
        Assert.Contains(log.Warnings, w => w.Contains(enforcingAgency.ToString()) && w.Contains("lookup.run") && w.Contains("enforces"));
        Assert.All(EditedRoleLookupGrant.Grants, g => Assert.Contains(g.Permission, RolePermissions.For(g.Role)));
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: a role stripped of one afterwards keeps it off.
        await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read"]);
        await RunAsync(h, EditedRoleLookupGrant.RunAsync);
        Assert.Equal("incident.read", (await RolesAsync(h)).Single(r => r.Id == officer).Permissions);
    }

    // ---- Field contact permissions for edited roles (roadmap 1.17 PR 2) ----

    [Fact]
    public async Task On_SQLite_edited_roles_gain_the_field_contact_permissions_their_defaults_hold_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsFieldContactsToEditedRolesAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_gain_the_field_contact_permissions_their_defaults_hold_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsFieldContactsToEditedRolesAsync(h);
    }

    /// <summary>
    /// What the step gives, as the defaults held it when it was written, and not read from them: it has run on databases since,
    /// so a later change of a default is another step's, never an edit of this one.
    /// </summary>
    [Fact]
    public void The_field_contact_step_gives_each_role_what_its_default_held_when_it_was_written()
    {
        Assert.Equal(
            [
                (RoleNames.Admin, "delete manage read review write"), (RoleNames.Analyst, "read"), (RoleNames.Command, "read"),
                (RoleNames.InvestigationsSupervisor, "read write"), (RoleNames.Investigator, "read write"),
                (RoleNames.Officer, "read write"), (RoleNames.Records, "manage read write"),
                (RoleNames.RecordsSupervisor, "manage read write"), (RoleNames.Supervisor, "delete read review write"),
            ],
            EditedRoleFieldContactGrant.Grants
                .GroupBy(g => g.Role)
                .Select(g => (g.Key, string.Join(' ', g.Select(x => x.Permission.Replace("fieldcontact.", "")).Order(StringComparer.Ordinal))))
                .OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.All(EditedRoleFieldContactGrant.Grants, g => Assert.Null(g.OnlyWith));
        // None gives a role more than its default holds.
        Assert.All(EditedRoleFieldContactGrant.Grants, g => Assert.Contains(g.Permission, RolePermissions.For(g.Role)));
    }

    private static async Task GrantsFieldContactsToEditedRolesAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        // Edited before the field contact permissions existed.
        var officer = await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "incident.write@own"], Before);
        var supervisor = await EditAsync(h, jurisdiction, agency, RoleNames.Supervisor, ["incident.read", "records.read"], Before);
        var records = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Records, ["records.read"], Before);
        var analyst = await EditAsync(h, jurisdiction, agency, RoleNames.Analyst, ["incident.read", "records.read"], Before);
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "admin.users"], Before);
        // Already holding the read: kept as it is, the rest added.
        var command = await EditAsync(h, jurisdiction, agency, RoleNames.Command, ["fieldcontact.read", "incident.read"], Before);
        var investigator = await EditAsync(h, jurisdiction, agency, RoleNames.Investigator, ["fieldcontact.read", "incident.read"], Before);
        // Roles whose default has none of them (need to know).
        var dispatcher = await EditAsync(h, jurisdiction, agency, RoleNames.Dispatcher, ["incident.read", "records.read"], Before);
        var auditor = await EditAsync(h, jurisdiction, agency, RoleNames.Auditor, ["audit.read"], Before);
        var technician = await EditAsync(h, jurisdiction, agency, RoleNames.EvidenceTechnician, ["incident.read", "records.read"], Before);

        var before = await RolesAsync(h);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        await RunAsync(h, EditedRoleFieldContactGrant.RunAsync);

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal("fieldcontact.read fieldcontact.write incident.read incident.write@own", after[officer]);
        Assert.Equal("fieldcontact.delete fieldcontact.read fieldcontact.review fieldcontact.write incident.read records.read", after[supervisor]);
        Assert.Equal("fieldcontact.manage fieldcontact.read fieldcontact.write records.read", after[records]);
        Assert.Equal("fieldcontact.read incident.read records.read", after[analyst]);
        Assert.Equal(
            "admin.roles admin.users fieldcontact.delete fieldcontact.manage fieldcontact.read fieldcontact.review fieldcontact.write",
            after[admin]);
        Assert.Equal("fieldcontact.read fieldcontact.write incident.read", after[investigator]);
        foreach (var untouched in new[] { command, dispatcher, auditor, technician })
            Assert.Equal(before.Single(r => r.Id == untouched).Permissions, after[untouched]);

        // One change row by the system for each role changed, MAC'd, and the chains seal without a break.
        var added = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore).ToList();
        Assert.Equal(new[] { officer, supervisor, records, analyst, admin, investigator }.Order(), added.Select(a => a.AggregateId).Order());
        Assert.All(added, a =>
        {
            Assert.Null(a.UserId);
            Assert.NotNull(a.RowMac);
            Assert.Contains("added ", a.Message);
        });
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: a role stripped of one afterwards keeps it off.
        await EditAsync(h, jurisdiction, agency, RoleNames.Officer, ["incident.read", "incident.write@own"]);
        var rowsNow = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;
        await RunAsync(h, EditedRoleFieldContactGrant.RunAsync);
        Assert.Equal(rowsNow, (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count);
        Assert.Equal("incident.read incident.write@own", (await RolesAsync(h)).Single(r => r.Id == officer).Permissions);
    }

    // ---- The geofile permission ----

    [Fact]
    public async Task On_SQLite_edited_admin_roles_gain_the_geofile_permission_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsTheGeofileToEditedAdminsAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_admin_roles_gain_the_geofile_permission_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsTheGeofileToEditedAdminsAsync(h);
    }

    private static async Task GrantsTheGeofileToEditedAdminsAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var agency = Guid.NewGuid();
        var admin = await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "location.read"], Before);
        // One that reads no locations could not open the page the permission is for; and no other role's default has it.
        var blind = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Admin, ["admin.roles"], Before);
        var records = await EditAsync(h, jurisdiction, agency, RoleNames.Records, ["location.read", "records.read"], Before);
        var rowsBefore = (await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Count;

        await RunAsync(h, EditedAdminGeofileGrant.RunAsync);

        var after = (await RolesAsync(h)).ToDictionary(r => r.Id, r => r.Permissions);
        Assert.Equal(
            ("admin.geofile admin.roles location.read", "admin.roles", "location.read records.read"), (after[admin], after[blind], after[records]));
        var row = Assert.Single((await RowsAsync(h, "AgencyRolePermissionsChangedDomainEvent")).Skip(rowsBefore));
        Assert.Equal((admin, true), (row.AggregateId, row.UserId is null && row.RowMac is not null));
        Assert.Contains("added ", row.Message);
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once: taken away afterwards, it stays away.
        await EditAsync(h, jurisdiction, agency, RoleNames.Admin, ["admin.roles", "location.read"]);
        await RunAsync(h, EditedAdminGeofileGrant.RunAsync);
        Assert.Equal("admin.roles location.read", (await RolesAsync(h)).Single(r => r.Id == admin).Permissions);
        // Never more than the default holds.
        Assert.All(EditedAdminGeofileGrant.Grants, g => Assert.Contains(g.Permission, RolePermissions.For(g.Role)));
    }

    // ---- Stray contributor grants ----

    [Fact]
    public async Task On_SQLite_contributor_grants_nothing_explains_are_ended_once()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await EndsStrayGrantsAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_contributor_grants_nothing_explains_are_ended_once()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await EndsStrayGrantsAsync(h);
    }

    private static async Task EndsStrayGrantsAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        var agency = AuditIntegrityHarness.AgencyA;
        await h.StartAllAsync();
        Guid record;
        await using (var scope = h.Services.CreateAsyncScope())
        using (SystemAccess.Begin())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = jurisdiction,
                AgencyId = agency,
                Details = new IncidentDetails { IncidentNum = "26-000123", LocalNum = "", CFSNum = "", Description = "A report." },
            });
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
            record = incident.Id;
        }
        var narrative = Guid.NewGuid();
        Guid User() => Guid.NewGuid();
        var (stray, lockOnly, saved, changedIt, namedIt, onItsNarrative, stamped, author) =
            (User(), User(), User(), User(), User(), User(), User(), User());

        await using (var scope = h.Services.CreateAsyncScope())
        using (SystemAccess.Begin())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            RecordAccessGrant Grant(Guid user, RecordAccessReason reason = RecordAccessReason.Contributor) =>
                new(jurisdiction, agency, RestrictableRecordTypes.Incident, record, user, reason, now);
            db.Set<RecordAccessGrant>().AddRange(
                Grant(stray), Grant(lockOnly), Grant(saved), Grant(changedIt), Grant(namedIt), Grant(onItsNarrative), Grant(stamped),
                Grant(author, RecordAccessReason.Author));
            // Explained: saved the incident (the rebuild restores it).
            db.IncidentContributors.Add(new IncidentContributor(jurisdiction, agency, record, saved, now));
            // Explained by a change row: on the record; naming it in the payload; on a narrative on it; stamped with it.
            db.AuditLogReadModels.Add(Change(changedIt, record, "Updated"));
            db.AuditLogReadModels.Add(Change(namedIt, Guid.NewGuid(), "Linked", payload: $"{{\"OwnerId\":\"{record}\"}}"));
            db.AuditLogReadModels.Add(Change(onItsNarrative, narrative, "Updated"));
            var stampedRow = Change(stamped, Guid.NewGuid(), "Updated");
            stampedRow.StampRestrictedRecord(record);
            db.AuditLogReadModels.Add(stampedRow);
            // Not explained: a lock on the record or its narrative only.
            db.AuditLogReadModels.Add(Change(lockOnly, record, "LockAcquired"));
            db.AuditLogReadModels.Add(Change(lockOnly, narrative, "LockReleased"));
            // The narrative on the record, written by someone else.
            db.NarrativeLinks.Add(new NarrativeLink(jurisdiction, narrative, NarrativeOwnerTypes.Incident, record, User(), displayOrder: 1));
            await db.SaveChangesAsync();
        }

        await RunAsync(h, StrayContributorGrantCleanup.RunAsync);

        await using (var db = h.RawRecords())
        {
            var left = await db.Set<RecordAccessGrant>().IgnoreQueryFilters().AsNoTracking().Select(g => g.UserId).ToListAsync();
            Assert.Equal(new[] { saved, changedIt, namedIt, onItsNarrative, stamped, author }.Order(), left.Order());
        }
        // One change row per grant ended, by the system, naming the record (its subject) and the user, so it can be given back.
        var rows = (await RowsAsync(h, "RecordAccessGrantEnded")).Where(a => a.Message.Contains("only opening a narrative")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(agency, row.AgencyId);
            Assert.Null(row.UserId);
            Assert.NotNull(row.RowMac);
            Assert.Equal(record, row.RestrictedRecordId);
        });
        Assert.Equal(
            new[] { stray, lockOnly }.Select(u => u.ToString()).Order(),
            rows.Select(r => JsonDocument.Parse(r.Payload).RootElement.GetProperty("grantedUserId").GetGuid().ToString()).Order());
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // Once.
        await RunAsync(h, StrayContributorGrantCleanup.RunAsync);
        Assert.Equal(2, (await RowsAsync(h, "RecordAccessGrantEnded")).Count(a => a.Message.Contains("only opening a narrative")));
    }

    private static AuditLogReadModel Change(Guid user, Guid aggregate, string action, string payload = "{}") => AuditLogReadModel.Create(
        Guid.NewGuid(), Guid.NewGuid(), "SomethingChangedDomainEvent", "Information", DateTime.UtcNow, AuditIntegrityHarness.Jurisdiction,
        aggregate, 1, "Incident", action, user, "Something changed.", payload, userDisplayName: "Someone", agencyId: AuditIntegrityHarness.AgencyA);

    // ---- Helpers ----

    private static async Task<StepLogger> RunAsync(AuditIntegrityHarness h, Func<IServiceProvider, ILogger, Task> step)
    {
        var logger = new StepLogger();
        await step(h.Services, logger);
        Assert.Empty(logger.Failures);
        return logger;
    }

    private static Task<StepLogger> RunAsync(AuditIntegrityHarness h, Func<IServiceProvider, ILogger, CancellationToken, Task> step)
        => RunAsync(h, (s, l) => step(s, l, CancellationToken.None));

    /// <summary>A change to a role as the Roles page makes one, against <paramref name="defaults"/> (today's by default).</summary>
    private static async Task<Guid> EditAsync(
        AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string roleName, IEnumerable<string> permissions, string[]? defaults = null)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AgencyRoles.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.AgencyId == agency && r.RoleName == roleName);
        if (row is null)
        {
            row = AgencyRole.Create(jurisdiction, agency, roleName);
            db.AgencyRoles.Add(row);
        }
        row.SetPermissions(permissions.ToArray(), defaults ?? RoleGrants.StoredDefaults(roleName).ToArray(), RoleGrants.StoredFallback(row));
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task SetAsync(AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string key, string value)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdiction, agency, key, value));
        await db.SaveChangesAsync();
    }

    private static async Task<List<AgencyRole>> RolesAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private static async Task<List<AuditLogReadModel>> RowsAsync(AuditIntegrityHarness h, string eventType)
    {
        await using var db = h.RawRecords();
        var type = eventType.EndsWith("DomainEvent", StringComparison.Ordinal) ? eventType[..^"DomainEvent".Length] : eventType;
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == type || a.ActionType == type)
            .OrderBy(a => a.OccurredOnUtc)
            .ToListAsync();
    }

    /// <summary>The step's log: failures, which fail the test, and warnings.</summary>
    private sealed class StepLogger : ILogger
    {
        public List<string> Failures { get; } = [];
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                Failures.Add($"{formatter(state, exception)} {exception}");
            else if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}
