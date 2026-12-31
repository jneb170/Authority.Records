using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Npgsql;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The data step of <c>GrantNewPermissionsToEditedRoles</c> (roadmap 1.21 PR 4, the owner's approval of 1 December), on a
/// real PostgreSQL: a database at the migration before it holds roles an agency edited; the migration gives an edited
/// Admin role what its default gained since roles became editable and an edited Command role <c>reports.public</c>,
/// keeps every list sorted, writes an audit row for each role it changes, and touches nothing else. Run again, it
/// changes nothing.
/// </summary>
public sealed class EditedRoleGrantTests
{
    private const string Before = "ReportFacts";

    /// <summary>What the Admin default held when roles became editable (#208, 25 November 2026).</summary>
    private static readonly string[] AdminWhenEditable =
    [
        "admin.agencies", "admin.charges", "admin.code-tables", "admin.config", "admin.maintenance", "admin.name-index",
        "admin.picklists", "admin.roles", "admin.users", "arrest.delete", "arrest.read", "arrest.write", "audit.read",
        "case.read", "case.supervise", "case.work", "charge.read", "charge.seed", "citation.delete", "citation.read",
        "citation.write", "config.read", "demo.test-data", "incident.archive", "incident.delete", "incident.read",
        "incident.reopen", "incident.void", "incident.write", "location.delete", "location.read", "location.write",
        "name.delete", "name.merge", "name.read", "name.write", "picklist.read", "records.delete", "records.read",
        "records.write",
    ];

    [Fact]
    public void The_admin_list_is_what_the_default_gained_since_roles_became_editable()
    {
        var admin = RolePermissions.For(RoleNames.Admin);
        Assert.All(EditedRoleGrant.AdminPermissions, p => Assert.Contains(p, admin));
        Assert.All(EditedRoleGrant.AdminPermissions, p => Assert.DoesNotContain(p, AdminWhenEditable));
        Assert.All(EditedRoleGrant.AdminPermissions, p => Assert.DoesNotContain(p, RolePermissions.RestrictedAccess));
        Assert.Contains(Permissions.ReportsRun, EditedRoleGrant.AdminPermissions);
        Assert.Contains(Permissions.ReportsBuild, EditedRoleGrant.AdminPermissions);
        Assert.Equal(EditedRoleGrant.AdminPermissions.Order(StringComparer.Ordinal), EditedRoleGrant.AdminPermissions);
        Assert.Equal(EditedRoleGrant.AdminPermissions.Count, EditedRoleGrant.AdminPermissions.Distinct().Count());

        // Every permission the Admin default holds today is one it held then, one this step gives, one a later step gives
        // edited roles (arrest.approve, roadmap 1.1 PR 7: ArrestReviewData, to every edited role that deletes arrests;
        // records.route, roadmap 1.3 PR 5 third part, D38: 1.3 PR 6's data step for edited roles gives it; audit.manage,
        // roadmap 1.4 PR 5c: the start-up step EditedAdminAuditManageGrant gives it to edited Admin roles; the evidence
        // permissions, roadmap 1.11 PR 2: the start-up step EditedRoleEvidenceGrant gives them to edited Admin roles; the interface
        // permissions, roadmap 1G.0 PR 1: the start-up step EditedRoleInterfaceGrant gives them to edited Admin roles; the field
        // contact permissions, roadmap 1.17 PR 2: the start-up step EditedRoleFieldContactGrant gives them; admin.geofile,
        // roadmap 1.12 PR 5a: the start-up step EditedAdminGeofileGrant gives it to edited Admin roles; lookup.configure, roadmap
        // 1G.1 PR 18a: the start-up step EditedRoleLookupGrant gives it to edited Admin roles), or one
        // added after the defaults were frozen as roles became editable (RolePermissions.AsOfRoleEditor), which an edited role
        // is shown as pending with no data step (1.3R, R9): incident.correct-number, the owner's ruling of 14 December 2026, and the
        // retention permissions, roadmap 1.20R PR 2.
        string[] pending = [Permissions.IncidentCorrectNumber, Permissions.RetentionRead, Permissions.RetentionHold, Permissions.RetentionWrite];
        Assert.All(pending, p => Assert.DoesNotContain(p, RolePermissions.AsOfRoleEditor(RoleNames.Admin)));
        Assert.Empty(admin.Except(AdminWhenEditable).Except(EditedRoleGrant.AdminPermissions)
            .Except([ArrestReviewData.Permission, Permissions.RecordsRoute, Permissions.AuditManage, .. pending])
            .Except(Shared.Infrastructure.Persistence.EditedRoleEvidenceGrant.Grants.Where(g => g.Role == RoleNames.Admin).Select(g => g.Permission))
            .Except(Shared.Infrastructure.Persistence.EditedRoleInterfaceGrant.Grants.Where(g => g.Role == RoleNames.Admin).Select(g => g.Permission))
            .Except(Shared.Infrastructure.Persistence.EditedRoleFieldContactGrant.Grants.Where(g => g.Role == RoleNames.Admin).Select(g => g.Permission))
            .Except(Shared.Infrastructure.Persistence.EditedRoleLookupGrant.Grants.Where(g => g.Role == RoleNames.Admin).Select(g => g.Permission))
            .Except(Shared.Infrastructure.Persistence.EditedAdminGeofileGrant.Grants.Select(g => g.Permission)));

        Assert.Equal(Permissions.ReportsPublic, EditedRoleGrant.CommandPermission);
        Assert.Contains(Permissions.ReportsPublic, RolePermissions.For(RoleNames.Command));
    }

    [PostgresFact]
    public async Task The_upgrade_gives_edited_admin_and_command_roles_what_their_defaults_gained_and_audits_each()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);

        var agency = Guid.NewGuid();
        // Edited before reports existed: lacks every permission the default gained; one it holds already is kept once.
        var admin = await AddRoleAsync(database, agency, RoleNames.Admin, "admin.roles admin.users incident.read warrant.read");
        var command = await AddRoleAsync(database, agency, RoleNames.Command, "audit.read incident.read");
        // Another role is never touched, nor is a Command role that holds it, one reset to its default, or a deleted one.
        var supervisor = await AddRoleAsync(database, agency, RoleNames.Supervisor, "incident.read");
        var holding = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Command, "incident.read reports.public");
        var reset = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Admin, null);
        var deleted = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Admin, "admin.roles", isDeleted: true);
        // A name that only contains a permission's is not that permission.
        var partial = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Command, "xreports.public reports.publicx");
        // An administrator who took warrant.delete and records.export off their role on the Roles page keeps them off.
        var narrowed = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Admin, "admin.roles admin.users");
        await AddRoleChangeAuditAsync(database, narrowed, removed: ["warrant.delete", "records.export"]);

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        var expectedAdmin = new[] { "admin.roles", "admin.users", "incident.read", "warrant.read" }
            .Concat(EditedRoleGrant.AdminPermissions).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(string.Join(' ', expectedAdmin), Stored(database, admin));
        Assert.Equal("audit.read incident.read reports.public", Stored(database, command));
        Assert.Equal("incident.read", Stored(database, supervisor));
        Assert.Equal("incident.read reports.public", Stored(database, holding));
        Assert.Null(Stored(database, reset));
        Assert.Equal("admin.roles", Stored(database, deleted));
        Assert.Equal("reports.public reports.publicx xreports.public", Stored(database, partial));
        var narrowedNow = Stored(database, narrowed)!.Split(' ');
        Assert.DoesNotContain("warrant.delete", narrowedNow);
        Assert.DoesNotContain("records.export", narrowedNow);
        Assert.Contains("reports.run", narrowedNow);
        Assert.Contains("warrant.validate", narrowedNow);

        // One audit row for each role changed, shaped as a change on the Roles page is, naming what it added.
        var audited = database.Query(
            "SELECT \"AggregateId\"::text FROM \"AuditTrailEntries\" WHERE \"EventType\" = 'AgencyRolePermissionsChanged' ORDER BY 1");
        Assert.Equal(new[] { admin, command, partial, narrowed, narrowed }.Select(id => id.ToString()).Order(StringComparer.Ordinal), audited);
        var row = database.Query(
            "SELECT \"RecordType\" || '|' || \"ActionType\" || '|' || \"Severity\" || '|' || \"Category\" || '|' || \"Outcome\" || '|' || \"Source\" || '|' || " +
            "\"AgencyId\"::text || '|' || coalesce(\"UserId\"::text, 'nobody') FROM \"AuditTrailEntries\" " +
            $"WHERE \"AggregateId\" = '{command}'").Single();
        Assert.Equal($"Role|PermissionsChanged|Warning|Change|Succeeded|System|{agency}|nobody", row);
        Assert.StartsWith("Role Command changed: added reports.public.",
            database.Query($"SELECT \"Message\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{command}'").Single());
        var payload = JsonDocument.Parse(database.Query($"SELECT \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{admin}'").Single()!);
        Assert.Equal("Admin", payload.RootElement.GetProperty("RoleName").GetString());
        Assert.Equal(
            EditedRoleGrant.AdminPermissions.Where(p => p != "warrant.read"),
            payload.RootElement.GetProperty("Added").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(payload.RootElement.GetProperty("Removed").EnumerateArray());
        Assert.StartsWith("Added by the upgrade", payload.RootElement.GetProperty("Reason").GetString());
        // The Admin role's list is longer than the message column: cut there with an ellipsis, whole in the payload.
        var adminMessage = database.Query($"SELECT \"Message\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{admin}'").Single()!;
        Assert.StartsWith("Role Admin changed: added admin.org, incident.approve, ", adminMessage);
        Assert.InRange(adminMessage.Length, 1, 512);

        // The application reads the stored roles as holding them.
        await using (var db = database.CreateAppContext())
        {
            var stored = await db.AgencyRoles.IgnoreQueryFilters().SingleAsync(r => r.Id == admin);
            Assert.Contains(Permissions.ReportsRun, stored.EffectivePermissions([]));
            Assert.Contains(Permissions.ReportsBuild, stored.EffectivePermissions([]));
        }

        // Run again, the step changes nothing and audits nothing.
        await using (var db = database.CreateAppContext())
        {
            await db.Database.ExecuteSqlRawAsync(EditedRoleGrant.Audit.Replace("{", "{{").Replace("}", "}}"));
            await db.Database.ExecuteSqlRawAsync(EditedRoleGrant.Grant.Replace("{", "{{").Replace("}", "}}"));
        }
        Assert.Equal(5, database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\"").Select(count => int.Parse(count!)).Single());
        Assert.Equal(string.Join(' ', expectedAdmin), Stored(database, admin));
    }

    private static async Task<Guid> AddRoleAsync(PostgresTestDatabase database, Guid agencyId, string role, string? permissions, bool isDeleted = false)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AgencyRoles\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"RoleName\", \"Permissions\", \"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, @role, @permissions, 3, now(), @by, @deleted, @row)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("permissions", (object?)permissions ?? DBNull.Value);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("deleted", isDeleted);
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    /// <summary>A change on the Roles page, as the application audits it (the event serialised as the payload).</summary>
    private static async Task AddRoleChangeAuditAsync(PostgresTestDatabase database, Guid roleId, string[] removed)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AuditTrailEntries\" (\"Id\", \"EventId\", \"EventType\", \"Severity\", \"OccurredOnUtc\", \"JurisdictionId\", \"AgencyId\", " +
            "\"AggregateId\", \"AggregateVersion\", \"RecordType\", \"ActionType\", \"UserId\", \"UserDisplayName\", \"Message\", \"Payload\", " +
            "\"Category\", \"Outcome\", \"Source\") VALUES (gen_random_uuid(), gen_random_uuid(), 'AgencyRolePermissionsChanged', 'Warning', now(), " +
            "@jurisdiction, NULL, @role, 4, 'Role', 'PermissionsChanged', gen_random_uuid(), 'An administrator', 'Role Admin changed.', @payload, " +
            "'Change', 'Succeeded', 'Ui')", connection);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("role", roleId);
        command.Parameters.AddWithValue("payload", JsonSerializer.Serialize(new
        {
            AgencyRoleId = roleId, JurisdictionId = database.TenantId, AgencyId = Guid.NewGuid(), RoleName = "Admin",
            Added = Array.Empty<string>(), Removed = removed, FollowsDefault = false,
        }));
        await command.ExecuteNonQueryAsync();
    }

    private static string? Stored(PostgresTestDatabase database, Guid roleId) =>
        database.Query($"SELECT \"Permissions\" FROM \"AgencyRoles\" WHERE \"Id\" = '{roleId}'").Single();
}
