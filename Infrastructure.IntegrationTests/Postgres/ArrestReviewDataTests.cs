using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Npgsql;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The data steps of <c>AddArrestReview</c> (roadmap 1.1 PR 7), on a real PostgreSQL: arrests past Draft become
/// NotRequired and drafts keep NotSubmitted; edited roles that delete arrests gain <c>arrest.approve</c>, each audited,
/// and no other role changes. Running the SQL again changes nothing.
/// </summary>
public sealed class ArrestReviewDataTests
{
    private const string Before = "SwitchOffRetiredVehicleRoles";
    private const string Migration = "AddArrestReview";

    [Fact]
    public void The_step_names_the_permission_and_the_roles_whose_defaults_hold_it()
    {
        Assert.Equal(Permissions.ArrestApprove, ArrestReviewData.Permission);
        Assert.Contains($"% {ArrestReviewData.Permission} %", ArrestReviewData.Audit);
        // The defaults of the time (frozen as the legacy sets, 1.3 PR 6) that gained arrest.approve are exactly those that
        // deleted arrests, as the step chooses. (The records supervisor of PR 6 deletes arrests and approves none.)
        Assert.Equal(
            RoleNames.BeforeDefaultRoleSet.Where(r => RolePermissions.Legacy(r).Contains(Permissions.ArrestDelete)).Order(StringComparer.Ordinal),
            RoleNames.BeforeDefaultRoleSet.Where(r => RolePermissions.Legacy(r).Contains(Permissions.ArrestApprove)).Order(StringComparer.Ordinal));
        // The status is compared by its stored number.
        Assert.Equal(0, (int)RecordStatus.Draft);
    }

    [PostgresFact]
    public async Task The_upgrade_marks_opened_arrests_not_required_and_grants_the_permission_to_edited_roles_that_delete_arrests()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);

        var draft = await AddArrestAsync(database, RecordStatus.Draft);
        var open = await AddArrestAsync(database, RecordStatus.Open);
        var closed = await AddArrestAsync(database, RecordStatus.Closed);

        var agency = Guid.NewGuid();
        var supervisor = await AddRoleAsync(database, agency, RoleNames.Supervisor, "arrest.delete arrest.read incident.read");
        var admin = await AddRoleAsync(database, agency, RoleNames.Admin, "admin.roles arrest.delete");
        // Does not delete arrests: left as it is. "arrest.deleted" is not a match for the whole name.
        var officer = await AddRoleAsync(database, agency, RoleNames.Officer, "arrest.read arrest.write arrest.deleted");
        var holding = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Supervisor, "arrest.approve arrest.delete");
        var reset = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Supervisor, null);
        var deleted = await AddRoleAsync(database, Guid.NewGuid(), RoleNames.Supervisor, "arrest.delete", isDeleted: true);

        await MigrateToAsync(database, Migration);

        Assert.Equal(ReviewStatuses.NotSubmitted, ReviewStatusOf(database, draft));
        Assert.Equal(ReviewStatuses.NotRequired, ReviewStatusOf(database, open));
        Assert.Equal(ReviewStatuses.NotRequired, ReviewStatusOf(database, closed));

        Assert.Equal("arrest.approve arrest.delete arrest.read incident.read", Stored(database, supervisor));
        Assert.Equal("admin.roles arrest.approve arrest.delete", Stored(database, admin));
        Assert.Equal("arrest.read arrest.write arrest.deleted", Stored(database, officer));
        Assert.Equal("arrest.approve arrest.delete", Stored(database, holding));
        Assert.Null(Stored(database, reset));
        Assert.Equal("arrest.delete", Stored(database, deleted));

        var audited = database.Query(
            "SELECT \"AggregateId\"::text FROM \"AuditTrailEntries\" WHERE \"EventType\" = 'AgencyRolePermissionsChanged' ORDER BY 1");
        Assert.Equal(new[] { supervisor, admin }.Select(id => id.ToString()).Order(StringComparer.Ordinal), audited);
        var row = database.Query(
            "SELECT \"RecordType\" || '|' || \"ActionType\" || '|' || \"Severity\" || '|' || \"Outcome\" || '|' || \"AgencyId\"::text || '|' || coalesce(\"UserId\"::text, 'nobody') " +
            $"FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{supervisor}'").Single();
        Assert.Equal($"Role|PermissionsChanged|Warning|Succeeded|{agency}|nobody", row);
        var payload = JsonDocument.Parse(database.Query($"SELECT \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{supervisor}'").Single()!);
        Assert.Equal("arrest.approve", payload.RootElement.GetProperty("Added")[0].GetString());

        // Running the role statements again changes nothing.
        foreach (var sql in new[] { ArrestReviewData.Audit, ArrestReviewData.Grant })
            database.Query(sql);
        Assert.Equal(2, database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\" WHERE \"EventType\" = 'AgencyRolePermissionsChanged'").Select(int.Parse).Single());
        Assert.Equal("arrest.approve arrest.delete arrest.read incident.read", Stored(database, supervisor));

        // The application reads the stored role as holding it, once the database is upgraded to the model it reads with (later
        // migrations add columns to the table, such as 1.3 PR 6's Basis).
        await using (var db = database.CreateAppContext())
        {
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();
            var stored = await db.AgencyRoles.IgnoreQueryFilters().SingleAsync(r => r.Id == supervisor);
            Assert.Contains(Permissions.ArrestApprove, stored.EffectivePermissions([]));
        }
    }

    private static async Task MigrateToAsync(PostgresTestDatabase database, string migration)
    {
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task<Guid> AddArrestAsync(PostgresTestDatabase database, RecordStatus status)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"Arrests\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"ArrestedAt\", \"ArrestedAtTimeUnknown\", \"IsFinalized\", \"ArrestNum\", " +
            "\"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\", \"Status\", \"ContentVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, now()::timestamp, false, false, 'AR-1', 1, now(), @by, false, @row, @status, @content)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", database.AgencyId);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        command.Parameters.AddWithValue("status", (int)status);
        command.Parameters.AddWithValue("content", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
        return id;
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

    private static string? ReviewStatusOf(PostgresTestDatabase database, Guid arrestId) =>
        database.Query($"SELECT \"ReviewStatus\" FROM \"Arrests\" WHERE \"Id\" = '{arrestId}'").Single();

    private static string? Stored(PostgresTestDatabase database, Guid roleId) =>
        database.Query($"SELECT \"Permissions\" FROM \"AgencyRoles\" WHERE \"Id\" = '{roleId}'").Single();
}
