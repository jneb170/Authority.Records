using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3R PR 3a, roles as data, on a real PostgreSQL: the migration adds <c>Kind</c> with a constant default and five
/// nullable columns to <c>AgencyRoles</c>, so a row stored before it is a default role's with none of them, and a row the
/// previous image inserts (which never names the new columns) is too. A row saved before records no <c>DefaultsSeen</c> and
/// is read against the defaults frozen as roles became data (R9). A custom row and a retired one keep what they store.
/// </summary>
public sealed class AgencyRolesAsDataTests
{
    private const string Before = "AddPermissionConflicts";

    [PostgresFact]
    public async Task A_row_stored_before_the_migration_is_a_default_role_read_against_the_frozen_defaults()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);

        var agency = Guid.NewGuid();
        var edited = await AddRoleAsync(database, agency, RoleNames.Officer, "incident.read name.read");
        var following = await AddRoleAsync(database, agency, RoleNames.Dispatcher, null);

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        // The previous image, still running beside the new schema, inserts as it always did: a default role.
        var insertedLater = await AddRoleAsync(database, agency, RoleNames.Supervisor, "incident.read");

        Assert.Equal(new string?[] { "Default", "Default", "Default" },
            database.Query($"SELECT \"Kind\" FROM \"AgencyRoles\" WHERE \"AgencyId\" = '{agency}'"));

        await using var read = database.CreateAppContext();
        var rows = await read.AgencyRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AgencyId == agency).ToDictionaryAsync(r => r.Id);
        Assert.Equal(3, rows.Count);
        foreach (var row in rows.Values)
        {
            Assert.Equal(AgencyRoleKind.Default, row.Kind);
            Assert.Null(row.DisplayName);
            Assert.Null(row.Description);
            Assert.Null(row.BasedOn);
            Assert.Null(row.RetiredAtUtc);
            Assert.Null(row.DefaultsSeen);
            // Saved before roles were data: read against the defaults frozen then (R9).
            Assert.True(RoleGrants.DefaultsSeen(row).SetEquals(RolePermissions.AsOfRoleEditor(row.RoleName)));
        }
        Assert.Equal("incident.read name.read", rows[edited].Permissions);
        Assert.Null(rows[following].Permissions);
        Assert.Equal(RoleNames.Supervisor, rows[insertedLater].RoleName);
    }

    [PostgresFact]
    public async Task A_custom_role_and_a_retired_role_keep_what_they_store()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        var retiredAt = new DateTime(2026, 12, 10, 15, 30, 0, DateTimeKind.Utc);
        var custom = AgencyRole.CreateCustom(database.TenantId, database.AgencyId, "custom-abcdef123456", "Reserve officer",
            "Part-time sworn officers", RoleNames.Officer, ["incident.read", "incident.write@own"],
            RoleGrants.StoredDefaults(RoleNames.Officer).ToArray(), copiedFrom: RoleNames.Officer);
        var empty = AgencyRole.CreateCustom(database.TenantId, database.AgencyId, "custom-000000000001", "Volunteer", null, null, [], null);
        var dispatcher = AgencyRole.Create(database.TenantId, database.AgencyId, RoleNames.Dispatcher);
        dispatcher.Rename("Telecommunicator", null);
        dispatcher.Retire(retiredAt);
        await using (var db = database.CreateAppContext())
        {
            db.AgencyRoles.AddRange(custom, empty, dispatcher);
            await db.SaveChangesAsync();
        }

        // Compared in an order of the test's own, not the database collation's.
        Assert.Equal(new string?[] { "Custom", "Custom", "Default" },
            database.Query($"SELECT \"Kind\" FROM \"AgencyRoles\" WHERE \"AgencyId\" = '{database.AgencyId}'").Order(StringComparer.Ordinal));

        await using var read = database.CreateAppContext();
        var rows = await read.AgencyRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AgencyId == database.AgencyId).ToDictionaryAsync(r => r.RoleName, StringComparer.Ordinal);

        var reserve = rows["custom-abcdef123456"];
        Assert.Equal(AgencyRoleKind.Custom, reserve.Kind);
        Assert.Equal(("Reserve officer", "Part-time sworn officers", RoleNames.Officer),
            (reserve.DisplayName, reserve.Description, reserve.BasedOn));
        Assert.Equal("incident.read incident.write@own", reserve.Permissions);
        Assert.True(RoleGrants.DefaultsSeen(reserve).SetEquals(RoleGrants.StoredDefaults(RoleNames.Officer)));

        // A custom role made empty stores an empty list, not null: it never follows a default (R2).
        Assert.Equal(string.Empty, rows["custom-000000000001"].Permissions);
        Assert.Null(rows["custom-000000000001"].DefaultsSeen);
        Assert.Empty(RoleGrants.DefaultsSeen(rows["custom-000000000001"]));

        var retired = rows[RoleNames.Dispatcher];
        Assert.Equal(retiredAt, retired.RetiredAtUtc);
        Assert.Equal(DateTimeKind.Utc, retired.RetiredAtUtc!.Value.Kind);
        Assert.Equal("Telecommunicator", retired.DisplayName);
        Assert.Null(retired.Permissions);
    }

    // As the previous image inserts a role: none of the columns roles as data added.
    private static async Task<Guid> AddRoleAsync(PostgresTestDatabase database, Guid agencyId, string role, string? permissions)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AgencyRoles\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"RoleName\", \"Permissions\", \"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, @role, @permissions, 1, now(), @by, false, @row)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("permissions", (object?)permissions ?? DBNull.Value);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }
}
