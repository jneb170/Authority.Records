using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Entities.Interfaces;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The upgrade that brings the decisions, the limits and what a stop counts from (roadmap 1G.0 PR 23, automatic acceptance A10, A16 and
/// A27; migration <c>AddInterfaceAcceptanceDecisions</c>) on a real PostgreSQL, from the last migration of the release before
/// (<c>AddInterfaceAcceptanceRules</c>): every stored connection gets the default limits and nothing else of it changes, no row is
/// written, the release before can still add a connection without naming a column it does not know, and this release stops a connection
/// on what the upgrade left.
/// </summary>
public sealed class AcceptanceDecisionsMigrationTests
{
    private const string Before = "AddInterfaceAcceptanceRules";
    private const string Migration = "AddInterfaceAcceptanceDecisions";
    private static readonly DateTime At = new(2026, 12, 28, 18, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task The_upgrade_gives_each_connection_the_default_limits_and_changes_nothing_else_of_it()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);

        var on = await AddConnectionAsync(database, accepts: true, version: 7);
        var off = await AddConnectionAsync(database, accepts: false);
        var retired = await AddConnectionAsync(database, accepts: true, status: "Retired");
        // A stop is the release before's to honour already: its two columns came with its own migration.
        var stopped = await AddConnectionAsync(database, accepts: false, stoppedFor: "OurErrors");
        await AddRuleAsync(database, on, InterfaceAcceptanceKinds.ReportDraft, nameof(InterfaceAcceptancePosition.On));
        await AddRuleAsync(database, on, InterfaceAcceptanceKinds.ReportCorrection, nameof(InterfaceAcceptancePosition.On));

        await MigrateToAsync(database, Migration);

        string Limits(Guid connection) => database.Query(
            "SELECT \"AcceptanceHourlyLimit\"::text || '|' || \"AcceptanceOverruledLimit\"::text || '|' || \"AcceptanceLimitsRevision\"::text || '|' || " +
            "coalesce(\"AcceptanceCountedFromUtc\"::text, 'never') || '|' || coalesce(\"ProposedHourlyLimit\"::text, 'none') || '|' || " +
            "coalesce(\"ProposedOverruledLimit\"::text, 'none') || '|' || coalesce(\"LimitsProposedByUserId\"::text, 'nobody') || '|' || " +
            $"coalesce(\"LimitsProposedAtUtc\"::text, 'never') FROM \"InterfaceConnections\" WHERE \"Id\" = '{connection}'").Single()!;
        // The numbers are the code's defaults, so a connection the upgrade met and one made afterwards start alike.
        var defaults = $"{InterfaceConnection.HourlyLimitDefault}|{InterfaceConnection.OverruledLimitDefault}|0|never|none|none|nobody|never";
        Assert.Equal("30|3|0|never|none|none|nobody|never", defaults);
        Assert.All(new[] { on, off, retired, stopped }, c => Assert.Equal(defaults, Limits(c)));

        // Nothing else of a connection moved: its version, the older column, a stop, its rules.
        string Kept(Guid connection) => database.Query(
            "SELECT \"Version\"::text || '|' || \"AcceptsAutomatically\"::text || '|' || coalesce(\"AcceptanceStopReason\", 'not stopped') || '|' || " +
            $"(\"AcceptanceStoppedUtc\" IS NOT NULL)::text FROM \"InterfaceConnections\" WHERE \"Id\" = '{connection}'").Single()!;
        Assert.Equal(("7|true|not stopped|false", "1|false|not stopped|false", "1|true|not stopped|false", "1|false|OurErrors|true"),
            (Kept(on), Kept(off), Kept(retired), Kept(stopped)));
        Assert.Equal(["report-correction|On|1", "report-draft|On|1"], database.Query(
            "SELECT \"Kind\" || '|' || \"Position\" || '|' || \"Revision\"::text FROM \"InterfaceConnectionAcceptances\" " +
            $"WHERE \"ConnectionId\" = '{on}' ORDER BY \"Kind\"").Select(r => r!));

        // It writes no row: no decision, no line of history, no audit row (runbook, Migrations, rule 7).
        Assert.Equal(("0", "0", "0"), (
            database.Query("SELECT count(*)::text FROM \"InterfaceAcceptanceDecisions\"").Single(),
            database.Query("SELECT count(*)::text FROM \"InterfaceConnectionChanges\"").Single(),
            database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\"").Single()));

        // The release before, put back by a rollback, adds a connection and names none of the new columns: the database fills them in.
        var addedByTheReleaseBefore = await AddConnectionAsync(database, accepts: false);
        Assert.Equal(defaults, Limits(addedByTheReleaseBefore));

        // Who asked the engine last is unknown of a suggestion that release writes, and it need not name the column.
        Assert.Equal(["YES"], database.Query(
            "SELECT is_nullable FROM information_schema.columns WHERE table_name = 'InterfaceSuggestions' AND column_name = 'AskedLive'").Select(r => r!));

        // This release reads what the upgrade left, and stops a connection on it in one save, with its line of history by the system.
        await using (var db = database.CreateAppContext())
        {
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();
            var connection = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == on);
            Assert.Equal((InterfaceConnection.HourlyLimitDefault, InterfaceConnection.OverruledLimitDefault, 0, false, null),
                (connection.AcceptanceHourlyLimit, connection.AcceptanceOverruledLimit, connection.AcceptanceLimitsRevision,
                 connection.AcceptanceIsStopped, connection.AcceptanceCountedFromUtc));
            var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().Where(r => r.ConnectionId == on).ToListAsync();
            Assert.True(connection.StopAcceptance(rules, InterfaceAcceptanceStopReasons.TooMany, "more than 30 were accepted within an hour", At));
            await db.SaveChangesAsync();

            // A connection the release before stopped, by whatever name: this release finds it stopped, and stops it no second time.
            var already = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == stopped);
            Assert.True(already.AcceptanceIsStopped);
            Assert.False(already.StopAcceptance([], InterfaceAcceptanceStopReasons.TooMany, "more than 30 were accepted within an hour", At));
        }

        // What the release before reads of the stop: its two columns, and the older column saying off.
        Assert.Equal("8|false|TooMany|true", Kept(on));
        Assert.Equal([$"8|AutomaticAcceptance|{Guid.Empty}"], database.Query(
            "SELECT \"ConnectionVersion\"::text || '|' || \"Kind\" || '|' || \"ChangedByUserId\"::text FROM \"InterfaceConnectionChanges\" " +
            $"WHERE \"ConnectionId\" = '{on}'").Select(r => r!));
    }

    private static async Task MigrateToAsync(PostgresTestDatabase database, string migration)
    {
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration);
    }

    /// <summary>A connection as the release before writes it: the columns of its own model and no other.</summary>
    private static async Task<Guid> AddConnectionAsync(
        PostgresTestDatabase database, bool accepts, string status = "Live", long version = 1, string? stoppedFor = null)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"InterfaceConnections\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"ConnectorKey\", \"Name\", \"Status\", \"AcceptsAutomatically\", " +
            "\"AcceptanceStoppedUtc\", \"AcceptanceStopReason\", " +
            "\"AgreementDestinationKind\", \"AgreementNoOtherUseOfData\", \"AgreementSecurityAddendumSigned\", \"AgreementVendorCloud\", " +
            "\"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, 'cad-file-import', 'Dispatch', @status, @accepts, @stopped, @reason, 'OwnSystem', false, false, false, " +
            "@version, now(), @by, false, @row)",
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", database.AgencyId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("accepts", accepts);
        command.Parameters.AddWithValue("stopped", stoppedFor is null ? DBNull.Value : At.AddHours(-1));
        command.Parameters.AddWithValue("reason", (object?)stoppedFor ?? DBNull.Value);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    /// <summary>A rule as the upgrade before wrote one for a ticked connection.</summary>
    private static async Task AddRuleAsync(PostgresTestDatabase database, Guid connectionId, string kind, string position)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var columns = database.Query(
            "SELECT column_name FROM information_schema.columns WHERE table_name = 'InterfaceConnectionAcceptances' AND is_nullable = 'NO' ORDER BY column_name")
            .Select(c => c!).ToArray();
        // The table as that release made it: a column this test does not name would fail the insert here, not pass unseen.
        Assert.Equal(
            ["AgencyId", "ChangedAtUtc", "ConnectionId", "Id", "JurisdictionId", "Kind", "OptionsJson", "Position", "Revision"],
            columns);
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"InterfaceConnectionAcceptances\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"ConnectionId\", \"Kind\", \"Position\", \"OptionsJson\", " +
            "\"Revision\", \"ChangedAtUtc\", \"CarriedOverFrom\") " +
            "VALUES (@id, @jurisdiction, @agency, @connection, @kind, @position, '{}', 1, now(), 'Checkbox')", connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", database.AgencyId);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("position", position);
        await command.ExecuteNonQueryAsync();
    }
}
