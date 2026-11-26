using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// The SQLite migration that adds report review (roadmap 1.1; production runs SQLite) on data that existed before
/// it: drafts go through review, opened reports keep their meaning, customised supervisory roles get the new
/// approve permission with a row in the agency's audit trail, and each report's last modifier counts as a writer.
/// </summary>
public sealed class ReportReviewMigrationTests : IDisposable
{
    private const string Before = "20261126043838_AddCitationEarlierHearingDemand";
    private const string After = "20261126163345_AddReportReview";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ReportReviewMigrationTests() => _connection.Open();

    [Fact]
    public async Task Existing_reports_roles_and_authors_are_carried_over()
    {
        await using var db = NewDb();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Before);

        var author = Guid.NewGuid();
        var editor = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var opened = Guid.NewGuid();
        Insert("Incidents", new() { ["Id"] = draft, ["AgencyId"] = _agencyId, ["RecordNumber"] = 1, ["IncidentNum"] = "26-000001", ["Status"] = 0, ["CreatedBy"] = author, ["ModifiedBy"] = editor, ["ModifiedAt"] = "2026-11-20 10:00:00" });
        // Last changed by the sergeant who closed it: a status change, not authorship.
        Insert("Incidents", new() { ["Id"] = opened, ["AgencyId"] = _agencyId, ["RecordNumber"] = 2, ["IncidentNum"] = "26-000002", ["Status"] = 2, ["CreatedBy"] = author, ["ModifiedBy"] = editor });

        var supervisors = Guid.NewGuid();
        var officers = Guid.NewGuid();
        var already = Guid.NewGuid();
        Insert("AgencyRoles", new() { ["Id"] = supervisors, ["AgencyId"] = _agencyId, ["RoleName"] = "Supervisor", ["Permissions"] = "incident.read incident.reopen incident.write" });
        Insert("AgencyRoles", new() { ["Id"] = officers, ["AgencyId"] = _agencyId, ["RoleName"] = "Officer", ["Permissions"] = "incident.read incident.write" });
        Insert("AgencyRoles", new() { ["Id"] = already, ["AgencyId"] = _agencyId, ["RoleName"] = "Admin", ["Permissions"] = null });

        await migrator.MigrateAsync(After);

        Assert.Equal("NotSubmitted", Scalar($"SELECT ReviewStatus FROM Incidents WHERE Id = '{Up(draft)}'"));
        Assert.Equal("NotRequired", Scalar($"SELECT ReviewStatus FROM Incidents WHERE Id = '{Up(opened)}'"));

        Assert.Contains("incident.approve", Scalar($"SELECT Permissions FROM AgencyRoles WHERE Id = '{Up(supervisors)}'"));
        Assert.DoesNotContain("incident.approve", Scalar($"SELECT Permissions FROM AgencyRoles WHERE Id = '{Up(officers)}'"));
        Assert.Null(Scalar($"SELECT Permissions FROM AgencyRoles WHERE Id = '{Up(already)}'"));

        // One audit row, for the role that changed, in the agency's trail, as a system change.
        Assert.Equal("1", Scalar("SELECT CAST(COUNT(*) AS TEXT) FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'"));
        Assert.Equal(Up(supervisors), Scalar("SELECT AggregateId FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'"));
        Assert.Equal(Up(_agencyId), Scalar("SELECT AgencyId FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'"));
        Assert.Null(Scalar("SELECT UserId FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'"));
        Assert.StartsWith("Role Supervisor changed: added incident.approve", Scalar("SELECT Message FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'"));
        var id = Scalar("SELECT Id FROM AuditTrailEntries WHERE EventType = 'SystemPermissionGranted'");
        Assert.True(Guid.TryParse(id, out _), id);

        // The draft's editor is a writer; the closed report's last modifier only closed it, so nothing is added.
        Assert.Equal(Up(editor), Scalar($"SELECT UserId FROM IncidentContributors WHERE IncidentId = '{Up(draft)}'"));
        Assert.Equal("0", Scalar($"SELECT CAST(COUNT(*) AS TEXT) FROM IncidentContributors WHERE IncidentId = '{Up(opened)}'"));

        // The rest of the chain applies, and EF reads the migrated rows.
        await migrator.MigrateAsync();
        await using var reread = NewDb();
        var contributor = await reread.IncidentContributors.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(editor, contributor.UserId);
    }

    private static string Up(Guid id) => id.ToString().ToUpperInvariant();

    private void Insert(string table, Dictionary<string, object?> values)
    {
        values.TryAdd("Id", Guid.NewGuid());
        values.TryAdd("JurisdictionId", _jurisdictionId);
        using (var info = _connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                var (name, type, notNull, hasDefault) = (reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), !reader.IsDBNull(4));
                if (notNull && !hasDefault && !values.ContainsKey(name))
                    values[name] = type switch { "INTEGER" => 0, "BLOB" => Array.Empty<byte>(), _ => "" };
            }
        }
        using var insert = _connection.CreateCommand();
        insert.CommandText = $"INSERT INTO {table} ({string.Join(", ", values.Keys.Select(k => $"[{k}]"))}) " +
                             $"VALUES ({string.Join(", ", values.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var value in values.Values)
            insert.Parameters.AddWithValue($"$p{n++}", value switch
            {
                null => DBNull.Value,
                Guid g => g.ToString().ToUpperInvariant(),
                _ => value,
            });
        insert.ExecuteNonQuery();
    }

    private string? Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private AppDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>()
            .Options;
        return new AppDbContext(options, new TestTenantProvider(_jurisdictionId), new TestDomainEventDispatcher());
    }

    public void Dispose() => _connection.Dispose();
}
