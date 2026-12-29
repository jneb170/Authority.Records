using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The upgrade that brings the batches, the file rule and the second person who ends the agency's requirement (roadmap 1G.0 PR 23, second part, automatic
/// acceptance A13, A27 and A28; migration <c>AddInterfaceAcceptanceBatches</c>) on a real PostgreSQL, from the last migration before it
/// (<c>LocationLegacyCoordinatesText</c>): every stored connection asks about a file of more than thirty and nothing else of it changes, no row is written, and
/// the release before still adds a connection and a setting without naming a column it does not know.
/// </summary>
public sealed class AcceptanceBatchesMigrationTests
{
    private const string Before = "LocationLegacyCoordinatesText";
    private const string Migration = "AddInterfaceAcceptanceBatches";
    private static readonly DateTime At = new(2026, 12, 29, 18, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task The_upgrade_lets_no_larger_file_through_and_changes_nothing_else()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);
        var live = await AddConnectionAsync(database, version: 7);
        var retired = await AddConnectionAsync(database, status: "Retired");
        var held = await AddSettingAsync(database, "On");

        await MigrateToAsync(database, Migration);

        string Rule(Guid connection) => database.Query(
            "SELECT \"Version\"::text || '|' || \"AcceptsFilesOfAnySize\"::text || '|' || \"LargestFileUnasked\"::text || '|' || \"FileRuleRevision\"::text || '|' || " +
            "coalesce(\"FileRuleSetByUserId\"::text, 'nobody') || '|' || coalesce(\"ProposedAnySize\"::text, 'none') || '|' || coalesce(\"ProposedLargestFile\"::text, 'none') || '|' || " +
            "coalesce(\"FileRuleProposedByUserId\"::text, 'nobody') || '|' || coalesce(\"FileRuleProposedAtUtc\"::text, 'never') " +
            $"FROM \"InterfaceConnections\" WHERE \"Id\" = '{connection}'").Single()!;
        // The number is the code's default, so a connection the upgrade met and one made afterwards start alike.
        Assert.Equal(30, InterfaceConnection.LargestFileUnaskedDefault);
        Assert.Equal(("7|false|30|0|nobody|none|none|nobody|never", "1|false|30|0|nobody|none|none|nobody|never"), (Rule(live), Rule(retired)));
        Assert.Equal(["On|nobody|never"], database.Query(
            "SELECT \"Value\" || '|' || coalesce(\"EndProposedByUserId\"::text, 'nobody') || '|' || coalesce(\"EndProposedAtUtc\"::text, 'never') " +
            $"FROM \"AgencyConfigurations\" WHERE \"Id\" = '{held}'").Select(r => r!));

        // It writes no row: no batch, no line of history, no audit row (runbook, Migrations, rule 7).
        Assert.Equal(("0", "0", "0"), (
            database.Query("SELECT count(*)::text FROM \"InterfaceAcceptanceBatches\"").Single(),
            database.Query("SELECT count(*)::text FROM \"InterfaceConnectionChanges\"").Single(),
            database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\"").Single()));

        // The release before, put back by a rollback, adds a connection and a setting and names none of the new columns, and need not name one of a message
        // or a suggestion.
        Assert.Equal("1|false|30|0|nobody|none|none|nobody|never", Rule(await AddConnectionAsync(database)));
        await AddSettingAsync(database, "On", agency: Guid.NewGuid());
        Assert.Equal(["YES", "YES", "YES", "YES"], database.Query(
            "SELECT is_nullable FROM information_schema.columns WHERE table_name IN ('InterfaceSuggestions', 'InterfaceMessages') " +
            "AND column_name IN ('AcceptanceBatchId', 'BatchConfirmedUtc', 'TryFailedUtc')").Select(r => r!));

        // This release reads what the upgrade left, and writes on it.
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        var connection = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == live);
        connection.SetFileRule(false, 200, 0, secondPersonRequired: true, one, At);
        connection.ConfirmFileRule(1, two, At.AddMinutes(1));
        db.InterfaceAcceptanceBatches.Add(InterfaceAcceptanceBatch.Of(connection, InterfaceAcceptanceBatchOrigins.File, 5000, one, At));
        var setting = await db.AgencyConfigurations.IgnoreQueryFilters().SingleAsync(c => c.Id == held);
        setting.ProposeEnd(one, At);
        setting.ConfirmEnd(At, two, At.AddMinutes(1));
        await db.SaveChangesAsync();
        Assert.Equal($"9|false|200|2|{two}|none|none|nobody|never", Rule(live));
        Assert.Equal(["File|5000|waits"], database.Query(
            "SELECT \"Origin\" || '|' || \"Size\"::text || '|' || coalesce(\"LetThrough\", 'waits') FROM \"InterfaceAcceptanceBatches\"").Select(r => r!));
        Assert.Equal(["Off"], database.Query($"SELECT \"Value\" FROM \"AgencyConfigurations\" WHERE \"Id\" = '{held}'").Select(r => r!));
    }

    private static async Task MigrateToAsync(PostgresTestDatabase database, string migration)
    {
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration);
    }

    /// <summary>A connection as the release before writes it: the columns of its own model and no other.</summary>
    private static async Task<Guid> AddConnectionAsync(
        PostgresTestDatabase database, string status = "Live", long version = 1)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"InterfaceConnections\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"ConnectorKey\", \"Name\", \"Status\", \"AcceptsAutomatically\", " +
            "\"AgreementDestinationKind\", \"AgreementNoOtherUseOfData\", \"AgreementSecurityAddendumSigned\", \"AgreementVendorCloud\", " +
            "\"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, 'cad-file-import', 'Dispatch', @status, false, 'OwnSystem', false, false, false, " +
            "@version, now(), @by, false, @row)",
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", database.AgencyId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    /// <summary>The agency's requirement of a second person as the release before stores it.</summary>
    private static async Task<Guid> AddSettingAsync(PostgresTestDatabase database, string value, Guid? agency = null)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AgencyConfigurations\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"Key\", \"Value\", \"Locked\", \"CreatedAt\", \"CreatedBy\", " +
            "\"IsDeleted\", \"RowVersion\", \"Version\") VALUES (@id, @jurisdiction, @agency, @key, @value, false, now(), @by, false, @row, 1)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agency ?? database.AgencyId);
        command.Parameters.AddWithValue("key", ConfigurationKeys.InterfaceSecondPersonActivates);
        command.Parameters.AddWithValue("value", value);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }
}
