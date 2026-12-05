using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Npgsql;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The data step of <c>SwitchOffRetiredVehicleRoles</c> (roadmap 1.9, D24; queued fix Q3), on a real PostgreSQL: a
/// database at the migration before it holds the vehicle-role items agencies were seeded before D24; the migration
/// switches off each Stolen or Recovered item still named as seeded, writes an audit row for each shaped as a switch-off
/// on the Picklists page, and leaves every other item as it is: one already off, deleted or renamed, another role, the
/// same values in another picklist. Running its SQL again changes nothing, and a new database gets no row.
/// </summary>
public sealed class RetiredVehicleRolesOffTests
{
    private const string Before = "AddVehicleInvolvements";
    private const string Migration = "SwitchOffRetiredVehicleRoles";
    private const string Roles = PicklistTypes.VehicleInvolvementRole;

    [Fact]
    public void The_step_names_the_picklist_and_the_roles_the_server_refuses()
    {
        Assert.Equal(PicklistTypes.VehicleInvolvementRole, RetiredVehicleRolesOff.PicklistType);
        Assert.Equal(
            VehicleInvolvementRoles.PropertyLossRoles.Select(r => r.ToLowerInvariant()).Order(StringComparer.Ordinal),
            RetiredVehicleRolesOff.Values.Order(StringComparer.Ordinal));
        Assert.All(RetiredVehicleRolesOff.Values, v => Assert.True(VehicleInvolvementRoles.IsPropertyLoss(v)));
        // The defaults hold neither, so the seeder never gives either back.
        Assert.DoesNotContain(PicklistDefaults.For(PicklistTypes.VehicleInvolvementRole), d => VehicleInvolvementRoles.IsPropertyLoss(d.Value));

        // The SQL writes the picklist and the values out (a migration does not follow a rename): they are these.
        foreach (var sql in new[] { RetiredVehicleRolesOff.Audit, RetiredVehicleRolesOff.SwitchOff })
        {
            Assert.Contains($"\"PicklistType\" = '{RetiredVehicleRolesOff.PicklistType}'", sql);
            Assert.Contains($"IN ({string.Join(", ", RetiredVehicleRolesOff.Values.Select(v => $"'{v}'"))})", sql);
        }
    }

    [PostgresFact]
    public async Task The_upgrade_switches_off_the_retired_roles_still_named_as_seeded_and_audits_each()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);

        var agency = database.AgencyId;
        var other = Guid.NewGuid();
        // Seeded before D24: switched off.
        var stolen = await AddItemAsync(database, agency, Roles, "Stolen", "Stolen", 2);
        var recovered = await AddItemAsync(database, agency, Roles, "Recovered", "Recovered", 3);
        // Added by hand with the value in another case, named in capitals with spaces round it: still the retired role.
        var byHand = await AddItemAsync(database, other, Roles, "stolen", " STOLEN ", 7, systemDefault: false);
        // The roles that stay.
        var suspect = await AddItemAsync(database, agency, Roles, "SuspectVehicle", "Suspect Vehicle", 0);
        var towed = await AddItemAsync(database, other, Roles, "Towed", "Towed", 4);
        // Renamed: the agency's own, left on, even when the new name still mentions the loss.
        var impounded = await AddItemAsync(database, other, Roles, "Recovered", "Impounded", 3);
        var stolenPlates = await AddItemAsync(database, Guid.NewGuid(), Roles, "Stolen", "Stolen Plates", 2);
        // Already switched off, and deleted: left as they are, with no audit row.
        var off = await AddItemAsync(database, Guid.NewGuid(), Roles, "Stolen", "Stolen", 2, active: false);
        var deleted = await AddItemAsync(database, Guid.NewGuid(), Roles, "Recovered", "Recovered", 3, deleted: true);
        // Not the role: a value that only starts with it, and the same values in other picklists.
        var plate = await AddItemAsync(database, agency, Roles, "StolenPlate", "StolenPlate", 5);
        var status = await AddItemAsync(database, agency, PicklistTypes.VehicleStatus, "Stolen", "Stolen", 0);
        var propertyRole = await AddItemAsync(database, agency, PicklistTypes.PropertyInvolvementRole, "Recovered", "Recovered", 1);
        // White space only .NET trims (a no-break space): the server refuses it, the SQL leaves it on (see the step).
        var noBreak = await AddItemAsync(database, Guid.NewGuid(), Roles, "Stolen ", "Stolen ", 2);
        Assert.True(VehicleInvolvementRoles.IsPropertyLoss("Stolen "));

        var before = new[] { stolen, recovered, byHand, suspect, towed, impounded, stolenPlates, off, deleted, plate, status, propertyRole, noBreak }
            .ToDictionary(id => id, id => Read(database, id));

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        // Switched off, its version and concurrency token moved as a save moves them; nothing else changes.
        var switchedOff = new[] { stolen, recovered, byHand };
        foreach (var id in switchedOff)
        {
            var after = Read(database, id);
            Assert.Equal(before[id] with { IsActive = false, Version = before[id].Version + 1, RowVersion = after.RowVersion }, after);
            Assert.NotEqual(before[id].RowVersion, after.RowVersion);
            Assert.Equal(16, after.RowVersion.Length / 2);
        }
        foreach (var id in before.Keys.Except(switchedOff))
            Assert.Equal(before[id], Read(database, id));

        // One audit row for each item switched off, shaped as a switch-off on the Picklists page, in the item's agency.
        Assert.Equal(
            switchedOff.Select(id => id.ToString()).Order(StringComparer.Ordinal),
            database.Query("SELECT \"AggregateId\"::text FROM \"AuditTrailEntries\" ORDER BY 1"));
        foreach (var (id, agencyId) in new[] { (stolen, agency), (recovered, agency), (byHand, other) })
        {
            var item = before[id];
            var page = AuditLogEntryFactory.CreateFromDomainEvent(
                new PicklistItemDeactivatedDomainEvent(id, Roles, item.Value, item.Label), database.TenantId, null, agencyId: agencyId);
            var row = ReadAudit(database, id);

            Assert.Equal(
                (page.EventType, page.Severity, page.RecordType, page.ActionType, page.Category, page.Outcome),
                (row.EventType, row.Severity, row.RecordType, row.ActionType, row.Category, row.Outcome));
            Assert.Equal(
                (database.TenantId.ToString(), agencyId.ToString(), (item.Version + 1).ToString(), (string?)null, "System", "System"),
                (row.JurisdictionId, row.AgencyId, row.AggregateVersion, row.UserId, row.UserDisplayName, row.Source));
            Assert.StartsWith(page.Message + " Switched off by the upgrade: ", row.Message);
            Assert.NotEqual(row.Id, row.EventId);

            var payload = JsonDocument.Parse(row.Payload).RootElement;
            Assert.Equal(id, payload.GetProperty("PicklistItemId").GetGuid());
            Assert.Equal((Roles, item.Value, item.Label),
                (payload.GetProperty("PicklistType").GetString(), payload.GetProperty("Value").GetString(), payload.GetProperty("Label").GetString()));
            Assert.Equal("SwitchOffRetiredVehicleRoles migration", payload.GetProperty("Source").GetString());
            Assert.StartsWith("Switched off by the upgrade", payload.GetProperty("Reason").GetString());
        }
        Assert.Equal("Picklist VehicleInvolvementRole: item \"stolen\" (\" STOLEN \") switched off.",
            AuditLogEntryFactory.CreateFromDomainEvent(
                new PicklistItemDeactivatedDomainEvent(byHand, Roles, "stolen", " STOLEN "), database.TenantId, null).Message);

        // The application reads the item as switched off, and its agency can switch it back on: the token the step gave
        // it is one a save accepts.
        await using (var db = database.CreateAppContext())
        {
            var item = await db.PicklistItems.IgnoreQueryFilters().SingleAsync(p => p.Id == stolen);
            Assert.False(item.IsActive);
            item.Activate();
            await db.SaveChangesAsync();
        }
        Assert.True(Read(database, stolen).IsActive);
        Assert.Equal(before[stolen].Version + 2, Read(database, stolen).Version);
    }

    [PostgresFact]
    public async Task The_longest_value_and_label_still_fit_the_message_column()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);
        // As long as the columns allow (100 and 200), and still the role as seeded once trimmed.
        var value = "Recovered" + new string(' ', 91);
        var label = "\t" + "RECOVERED" + new string(' ', 190);
        Assert.Equal((100, 200), (value.Length, label.Length));
        var id = await AddItemAsync(database, Guid.NewGuid(), Roles, value, label, 3);

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        Assert.False(Read(database, id).IsActive);
        var row = ReadAudit(database, id);
        Assert.InRange(row.Message.Length, 1, 512);
        Assert.EndsWith("a vehicle role with this value is refused.", row.Message);
        Assert.Equal(label, JsonDocument.Parse(row.Payload).RootElement.GetProperty("Label").GetString());
    }

    [PostgresFact]
    public async Task Running_the_step_again_changes_nothing()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);
        var agency = Guid.NewGuid();
        var stolen = await AddItemAsync(database, agency, Roles, "Stolen", "Stolen", 2);
        await AddItemAsync(database, agency, Roles, "Recovered", "Recovered", 3);
        await AddItemAsync(database, agency, Roles, "Towed", "Towed", 4);
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var items = Snapshot(database);
        var audit = AuditRows(database);
        Assert.Equal(2, audit.Count);

        await using (var db = database.CreateAppContext())
        {
            foreach (var sql in StepSql(db))
                await ExecuteAsync(database, sql);
        }

        Assert.Equal(items, Snapshot(database));
        Assert.Equal(audit, AuditRows(database));
        Assert.False(Read(database, stolen).IsActive);
    }

    [PostgresFact]
    public async Task A_new_database_gets_no_item_and_no_audit_row()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        await db.Database.MigrateAsync();

        Assert.Contains(db.Database.GetAppliedMigrations(), m => m.EndsWith("_" + Migration, StringComparison.Ordinal));
        Assert.Empty(Snapshot(database));
        Assert.Empty(AuditRows(database));

        // And the step's SQL, run again on the empty database, still writes nothing.
        foreach (var sql in StepSql(db))
            await ExecuteAsync(database, sql);
        Assert.Empty(Snapshot(database));
        Assert.Empty(AuditRows(database));
    }

    /// <summary>The migration's own SQL, as it ran: the audit statement, then the switch-off.</summary>
    private static IReadOnlyList<string> StepSql(DbContext db)
    {
        var migrations = db.GetService<IMigrationsAssembly>();
        var (_, type) = migrations.Migrations.Single(m => m.Key.EndsWith("_" + Migration, StringComparison.Ordinal));
        var sql = migrations.CreateMigration(type, db.Database.ProviderName!).UpOperations.OfType<SqlOperation>().Select(o => o.Sql).ToList();
        Assert.Equal(2, sql.Count);
        Assert.StartsWith("INSERT INTO \"AuditTrailEntries\"", sql[0].TrimStart());
        Assert.StartsWith("UPDATE \"PicklistItems\"", sql[1].TrimStart());
        return sql;
    }

    private static async Task ExecuteAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task MigrateToAsync(PostgresTestDatabase database, string migration)
    {
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task<Guid> AddItemAsync(
        PostgresTestDatabase database, Guid agencyId, string picklistType, string value, string label, int sortOrder,
        bool active = true, bool deleted = false, bool systemDefault = true)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"PicklistItems\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"PicklistType\", \"Value\", \"Label\", \"SortOrder\", " +
            "\"IsActive\", \"IsSystemDefault\", \"Version\", \"CreatedAt\", \"CreatedBy\", \"ModifiedAt\", \"ModifiedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, @type, @value, @label, @order, @active, @system, 3, now() - interval '30 days', @by, " +
            "now() - interval '20 days', @by, @deleted, @row)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("type", picklistType);
        command.Parameters.AddWithValue("value", value);
        command.Parameters.AddWithValue("label", label);
        command.Parameters.AddWithValue("order", sortOrder);
        command.Parameters.AddWithValue("active", active);
        command.Parameters.AddWithValue("system", systemDefault);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("deleted", deleted);
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    private sealed record Item(
        string PicklistType, string Value, string Label, int SortOrder, bool IsActive, bool IsSystemDefault, bool IsDeleted,
        long Version, string RowVersion, DateTime? ModifiedAt, Guid? ModifiedBy, Guid AgencyId);

    private static Item Read(PostgresTestDatabase database, Guid id)
    {
        using var connection = new NpgsqlConnection(database.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT \"PicklistType\", \"Value\", \"Label\", \"SortOrder\", \"IsActive\", \"IsSystemDefault\", \"IsDeleted\", \"Version\", " +
            "encode(\"RowVersion\", 'hex'), \"ModifiedAt\", \"ModifiedBy\", \"AgencyId\" FROM \"PicklistItems\" WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return new Item(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetBoolean(4), reader.GetBoolean(5),
            reader.GetBoolean(6), reader.GetInt64(7), reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetDateTime(9), reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetGuid(11));
    }

    private sealed record AuditRow(
        string Id, string EventId, string EventType, string Severity, string RecordType, string ActionType, string Category,
        string Outcome, string? JurisdictionId, string? AgencyId, string AggregateVersion, string? UserId, string? UserDisplayName,
        string Source, string Message, string Payload);

    private static AuditRow ReadAudit(PostgresTestDatabase database, Guid aggregateId)
    {
        using var connection = new NpgsqlConnection(database.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT \"Id\"::text, \"EventId\"::text, \"EventType\", \"Severity\", \"RecordType\", \"ActionType\", \"Category\", \"Outcome\", " +
            "\"JurisdictionId\"::text, \"AgencyId\"::text, \"AggregateVersion\"::text, \"UserId\"::text, \"UserDisplayName\", \"Source\", " +
            "\"Message\", \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = @id", connection);
        command.Parameters.AddWithValue("id", aggregateId);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        var row = new AuditRow(
            Text(0)!, Text(1)!, Text(2)!, Text(3)!, Text(4)!, Text(5)!, Text(6)!, Text(7)!, Text(8), Text(9), Text(10)!, Text(11), Text(12),
            Text(13)!, Text(14)!, Text(15)!);
        Assert.False(reader.Read());
        return row;
    }

    private static List<string?> Snapshot(PostgresTestDatabase database) => database.Query(
        "SELECT concat_ws('|', \"Id\", \"Value\", \"Label\", \"IsActive\", \"IsDeleted\", \"Version\", encode(\"RowVersion\", 'hex')) " +
        "FROM \"PicklistItems\" ORDER BY \"Id\"");

    private static List<string?> AuditRows(PostgresTestDatabase database) => database.Query(
        "SELECT concat_ws('|', \"Id\", \"AggregateId\", \"AggregateVersion\", \"Message\") FROM \"AuditTrailEntries\" ORDER BY \"Id\"");
}
