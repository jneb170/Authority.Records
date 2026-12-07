using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The data step of <c>AddRecordRestrictions</c> (roadmap 1.3, PR 4b), on a real PostgreSQL: a database at the migration
/// before it holds roles an agency edited; the migration gives <c>restricted.juvenile</c> to the edited Command,
/// Supervisor and Records roles that read incidents, arrests or citations, writes an audit row for each, and touches no
/// other role.
/// </summary>
public sealed class RestrictedJuvenileGrantTests
{
    private const string Before = "AddReadModelContentVersion";

    [PostgresFact]
    public async Task The_upgrade_gives_the_permission_to_the_edited_roles_whose_defaults_hold_it_and_audits_each()
    {
        // The permission the SQL names is the one the code checks, and the roles are the ones whose defaults hold it.
        Assert.Equal("restricted.juvenile", Permissions.RestrictedJuvenile);
        // The defaults of the time, frozen as the legacy sets (1.3 PR 6).
        Assert.Equal(
            new[] { RoleNames.Command, RoleNames.Records, RoleNames.Supervisor },
            RoleNames.BeforeDefaultRoleSet.Where(r => RolePermissions.Legacy(r).Contains(Permissions.RestrictedJuvenile)).Order(StringComparer.Ordinal));

        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);

        var agency = Guid.NewGuid();
        var supervisor = await AddRoleAsync(database, agency, RoleNames.Supervisor, "incident.read incident.write arrest.read name.read");
        var command = await AddRoleAsync(database, agency, RoleNames.Command, "citation.read audit.read");
        // An edited role whose default does not hold it: officers lose sight of juvenile records they took no part in.
        var officer = await AddRoleAsync(database, agency, RoleNames.Officer, "incident.read arrest.read citation.read");
        // Edited to read no record type: nothing to keep. "case.read" and a longer name are not a match for a whole name.
        var records = await AddRoleAsync(database, agency, RoleNames.Records, "name.read case.read xincident.read incident.readx");
        // Already holding it, reset to the default (null), and deleted: left as they are.
        var holding = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Supervisor, "incident.read restricted.juvenile");
        var reset = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Records, null);
        var deleted = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Command, "incident.read", isDeleted: true);

        // Up to this step only: a later data step (GrantNewPermissionsToEditedRoles) gives edited Command roles more.
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync("AddRecordRestrictions");

        Assert.Equal("incident.read incident.write arrest.read name.read restricted.juvenile", Stored(database, supervisor));
        Assert.Equal("citation.read audit.read restricted.juvenile", Stored(database, command));
        Assert.Equal("incident.read arrest.read citation.read", Stored(database, officer));
        Assert.Equal("name.read case.read xincident.read incident.readx", Stored(database, records));
        Assert.Equal("incident.read restricted.juvenile", Stored(database, holding));
        Assert.Null(Stored(database, reset));
        Assert.Equal("incident.read", Stored(database, deleted));

        // One audit row for each role changed, in its agency, shaped as a change on the Roles page is.
        var audited = database.Query(
            "SELECT \"AggregateId\"::text FROM \"AuditTrailEntries\" WHERE \"EventType\" = 'AgencyRolePermissionsChanged' ORDER BY 1");
        Assert.Equal(new[] { supervisor, command }.Select(id => id.ToString()).Order(StringComparer.Ordinal), audited);
        var row = database.Query(
            "SELECT \"RecordType\" || '|' || \"ActionType\" || '|' || \"Severity\" || '|' || \"Category\" || '|' || \"Outcome\" || '|' || \"Source\" || '|' || " +
            "\"AgencyId\"::text || '|' || coalesce(\"UserId\"::text, 'nobody') FROM \"AuditTrailEntries\" " +
            $"WHERE \"AggregateId\" = '{supervisor}'").Single();
        Assert.Equal($"Role|PermissionsChanged|Warning|Change|Succeeded|System|{agency}|nobody", row);
        var message = database.Query($"SELECT \"Message\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{supervisor}'").Single()!;
        Assert.StartsWith("Role Supervisor changed: added restricted.juvenile.", message);
        var payload = JsonDocument.Parse(database.Query($"SELECT \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{supervisor}'").Single()!);
        Assert.Equal("Supervisor", payload.RootElement.GetProperty("RoleName").GetString());
        Assert.Equal("restricted.juvenile", payload.RootElement.GetProperty("Added")[0].GetString());

        // The application reads the stored role as holding it, once the database is upgraded to the model it reads with (later
        // migrations add columns to the table, such as 1.3 PR 6's Basis).
        await using (var db = database.CreateAppContext())
        {
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();
            var stored = await db.AgencyRoles.IgnoreQueryFilters().SingleAsync(r => r.Id == supervisor);
            Assert.Contains(Permissions.RestrictedJuvenile, stored.EffectivePermissions([]));
        }
    }

    /// <summary>
    /// What the audit epochs rely on (roadmap 1.4 PR 5, <c>AuditEpochService</c>): once migrated, a new records database
    /// holds no row in any table of the model, so the start after the demo's nightly reset reads it as empty and moves the
    /// chain heads to a new epoch. The data step's INSERT copies from stored roles, and a new database has none;
    /// <c>MigrationSetModelTests</c> lets that one INSERT through on the strength of this test.
    /// </summary>
    [PostgresFact]
    public async Task A_new_database_holds_no_row_in_any_table_once_migrated()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        await db.Database.MigrateAsync();

        var tables = db.Model.GetEntityTypes()
            .Where(e => e.GetTableName() is not null)
            .Select(e => e.GetSchema() is { } schema ? $"\"{schema}\".\"{e.GetTableName()}\"" : $"\"{e.GetTableName()}\"")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Contains("\"AuditTrailEntries\"", tables);
        Assert.Contains("\"AgencyRoles\"", tables);

        var occupied = tables.Where(table => database.Query($"SELECT count(*)::text FROM (SELECT 1 FROM {table} LIMIT 1) AS any_row").Single() != "0").ToList();
        Assert.Empty(occupied);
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

    private static string? Stored(PostgresTestDatabase database, Guid roleId) =>
        database.Query($"SELECT \"Permissions\" FROM \"AgencyRoles\" WHERE \"Id\" = '{roleId}'").Single();
}
