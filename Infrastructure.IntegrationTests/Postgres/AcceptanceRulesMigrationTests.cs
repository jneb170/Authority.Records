using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Npgsql;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Persistence.Migrations.Postgres;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The upgrade that moves "Accept incoming data automatically" and the agency's drafts setting to rules per kind (roadmap 1G.0 PR 22,
/// automatic acceptance A23 to A25; migration <c>AddInterfaceAcceptanceRules</c>): what each stored choice becomes, what the release
/// before still reads afterwards, and that the names the migration wrote down are the ones the code uses.
/// </summary>
public sealed class AcceptanceRulesMigrationTests
{
    private const string Before = "CourtOrderSealCarriedOut";
    private const string Migration = "AddInterfaceAcceptanceRules";

    [Fact]
    public void The_migration_writes_the_names_and_options_the_code_reads()
    {
        // Each rule it writes is one this release would have written for the kind's default.
        Assert.Equal(InterfaceAcceptanceRegistry.ReportDraft.DefaultOptionsJson, AddInterfaceAcceptanceRules.DraftOptions);
        Assert.Equal(InterfaceAcceptanceRegistry.ReportCorrection.DefaultOptionsJson, AddInterfaceAcceptanceRules.CorrectionOptions);
        Assert.Equal(InterfaceAcceptanceCarriedOver.Checkbox, AddInterfaceAcceptanceRules.FromCheckbox);
        Assert.Equal(InterfaceAcceptanceCarriedOver.AgencySetting, AddInterfaceAcceptanceRules.FromSetting);
        Assert.Equal("On", nameof(InterfaceAcceptancePosition.On));
        Assert.Equal("Retired", nameof(InterfaceConnectionStatus.Retired));
        Assert.Equal("InterfaceCallDrafts", ConfigurationKeys.InterfaceCallDrafts);
        Assert.Equal(Guid.Empty, InterfaceConnectionChange.TheSystem);

        // The connectors that receive calls for service in this release, which is the list the migration froze: those every host
        // registers, and the demo's simulators, which declare themselves.
        using var harness = new Registry();
        var simulators = typeof(InterfaceConnectorRegistry).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IInterfaceConnector).IsAssignableFrom(t))
            .Select(t => t.GetProperty("Declared", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null))
            .OfType<InterfaceConnectorDescriptor>();
        Assert.Equal(
            harness.Connectors.Select(c => c.Descriptor).Concat(simulators)
                .Where(d => d.MessageTypes.Any(t => t.Key == CallForServiceMessage.Key && t.Direction != InterfaceDirection.Outbound))
                .Select(d => d.Key).Distinct().Order(StringComparer.Ordinal),
            AddInterfaceAcceptanceRules.CallConnectors.Order(StringComparer.Ordinal));
        Assert.Equal(InterfaceAcceptanceRegistry.OfferedBy(Shared.Infrastructure.Interfaces.Simulators.NorthlineCadConnector.Declared).Select(k => k.Key),
            [InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptanceKinds.ReportCorrection]);
    }

    [PostgresFact]
    public async Task The_upgrade_turns_each_stored_choice_into_rules_and_leaves_the_setting_off_for_the_release_before()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);

        Guid settingOn = Guid.NewGuid(), settingOff = Guid.NewGuid(), settingReset = Guid.NewGuid(), noSetting = Guid.NewGuid();
        await AddSettingAsync(database, settingOn, " on ", isDeleted: false);
        await AddSettingAsync(database, settingOff, "Off", isDeleted: false);
        // Reset to the default (off): the row stays, deleted, still saying what it said.
        await AddSettingAsync(database, settingReset, "On", isDeleted: true);

        var ticked = await AddConnectionAsync(database, noSetting, accepts: true, version: 7);
        var tickedWithSetting = await AddConnectionAsync(database, settingOn, accepts: true);
        var underSetting = await AddConnectionAsync(database, settingOn, accepts: false, connector: "northline-cad", version: 4);
        var neither = await AddConnectionAsync(database, noSetting, accepts: false);
        var settingSaysOff = await AddConnectionAsync(database, settingOff, accepts: false);
        var settingWasReset = await AddConnectionAsync(database, settingReset, accepts: false);
        var retiredUnderSetting = await AddConnectionAsync(database, settingOn, accepts: false, status: "Retired");
        var retiredTicked = await AddConnectionAsync(database, noSetting, accepts: true, status: "Retired");
        var notCalls = await AddConnectionAsync(database, settingOn, accepts: false, connector: "loopback");
        var deleted = await AddConnectionAsync(database, settingOn, accepts: true, isDeleted: true);

        await MigrateToAsync(database, Migration);

        string[] Rules(Guid connection) => [.. database.Query(
            "SELECT \"Kind\" || '|' || \"Position\" || '|' || \"OptionsJson\" || '|' || \"Revision\"::text || '|' || coalesce(\"ChangedByUserId\"::text, 'nobody') || '|' || \"CarriedOverFrom\" " +
            $"FROM \"InterfaceConnectionAcceptances\" WHERE \"ConnectionId\" = '{connection}' ORDER BY \"Kind\"").Select(r => r!)];
        string[] both =
        [
            "report-correction|On|{\"largest-time-change-hours\":24}|1|nobody|Checkbox",
            "report-draft|On|{}|1|nobody|Checkbox",
        ];
        Assert.Equal(both, Rules(ticked));
        // The checkbox says more than the setting: its mark wins, and the connection gets one drafts rule, not two.
        Assert.Equal(both, Rules(tickedWithSetting));
        Assert.Equal(["report-draft|On|{}|1|nobody|AgencySetting"], Rules(underSetting));
        Assert.Empty(Rules(neither));
        Assert.Empty(Rules(settingSaysOff));
        Assert.Empty(Rules(settingWasReset));
        Assert.Empty(Rules(retiredUnderSetting));
        // A retired connection that was ticked keeps its rules as its record; retired, it accepts nothing.
        Assert.Equal(both, Rules(retiredTicked));
        Assert.Empty(Rules(notCalls));
        Assert.Empty(Rules(deleted));

        // The rule's agency and jurisdiction are its connection's.
        Assert.Equal("0", database.Query(
            "SELECT count(*)::text FROM \"InterfaceConnectionAcceptances\" r JOIN \"InterfaceConnections\" c ON c.\"Id\" = r.\"ConnectionId\" " +
            "WHERE r.\"AgencyId\" <> c.\"AgencyId\" OR r.\"JurisdictionId\" <> c.\"JurisdictionId\"").Single());

        // A line of history per rule, by the system, at the versions after the one the connection had; its version moved with them.
        string[] History(Guid connection) => [.. database.Query(
            "SELECT \"ConnectionVersion\"::text || '|' || \"Kind\" || '|' || \"ChangedByUserId\"::text || '|' || \"Summary\" " +
            $"FROM \"InterfaceConnectionChanges\" WHERE \"ConnectionId\" = '{connection}' ORDER BY \"ConnectionVersion\"").Select(r => r!)];
        Assert.Equal(
            [
                $"8|AutomaticAcceptance|{Guid.Empty}|Draft reports from calls: set to accept clean ones automatically, carried over by the upgrade from this connection's \"Accept incoming data automatically\".",
                $"9|AutomaticAcceptance|{Guid.Empty}|Dispatch's corrections to reports: set to accept clean ones automatically, carried over by the upgrade from this connection's \"Accept incoming data automatically\".",
            ], History(ticked));
        Assert.Equal(
            [$"5|AutomaticAcceptance|{Guid.Empty}|Draft reports from calls: set to accept clean ones automatically, carried over by the upgrade from the agency's setting \"Start a draft report when dispatch says one is needed\", which is retired."],
            History(underSetting));
        Assert.Empty(History(neither));
        string Version(Guid connection) => database.Query($"SELECT \"Version\"::text FROM \"InterfaceConnections\" WHERE \"Id\" = '{connection}'").Single()!;
        Assert.Equal(("9", "5", "1"), (Version(ticked), Version(underSetting), Version(neither)));
        Assert.All(database.Query("SELECT length(\"Summary\")::text FROM \"InterfaceConnectionChanges\""), l => Assert.True(int.Parse(l!) <= 500));

        // What the release before reads: the column as it was, and the setting off everywhere, so that it starts a draft only where
        // the connection's own column says so. The reset row stays reset.
        string Column(Guid connection) => database.Query($"SELECT \"AcceptsAutomatically\"::text FROM \"InterfaceConnections\" WHERE \"Id\" = '{connection}'").Single()!;
        Assert.Equal(("true", "false", "false"), (Column(ticked), Column(underSetting), Column(neither)));
        Assert.Equal(["Off|false", "Off|false", "Off|true"],
            database.Query("SELECT \"Value\" || '|' || \"IsDeleted\"::text FROM \"AgencyConfigurations\" WHERE \"Key\" = 'InterfaceCallDrafts' ORDER BY \"IsDeleted\", \"AgencyId\"").Select(r => r!).Order(StringComparer.Ordinal));
        // No audit row: the connection's history is where an upgrade says what it did (runbook, Migrations, rule 7).
        Assert.Equal("0", database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\"").Single());

        // This release reads what the upgrade wrote, and its start-up step finds the column and the rules agreeing for a live connection.
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();
        var stored = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().AsNoTracking().Where(r => r.ConnectionId == ticked).ToListAsync();
        Assert.All(stored, r => Assert.Equal((true, InterfaceAcceptanceCarriedOver.Checkbox, null), (r.IsOn, r.CarriedOverFrom, r.ChangedByUserId)));
        var connection = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == ticked);
        Assert.False(connection.TakeOlderReleasesOff(stored, DateTime.UtcNow));
        Assert.False(connection.RefuseOlderReleasesTick(stored, DateTime.UtcNow));
        // The connection under the setting alone: its column is false and one rule is on, which is not the older release's "off".
        var one = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().AsNoTracking().Where(r => r.ConnectionId == underSetting).ToListAsync();
        var under = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == underSetting);
        Assert.False(under.TakeOlderReleasesOff(one, DateTime.UtcNow));
        Assert.False(under.RefuseOlderReleasesTick(one, DateTime.UtcNow));
    }

    private static async Task MigrateToAsync(PostgresTestDatabase database, string migration)
    {
        await using var db = database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration);
    }

    private static async Task<Guid> AddConnectionAsync(
        PostgresTestDatabase database, Guid agencyId, bool accepts, string connector = "cad-file-import", string status = "Live", bool isDeleted = false,
        long version = 1)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"InterfaceConnections\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"ConnectorKey\", \"Name\", \"Status\", \"AcceptsAutomatically\", " +
            "\"AgreementDestinationKind\", \"AgreementNoOtherUseOfData\", \"AgreementSecurityAddendumSigned\", \"AgreementVendorCloud\", " +
            "\"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, @connector, 'Dispatch', @status, @accepts, 'OwnSystem', false, false, false, @version, now(), @by, @deleted, @row)",
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("connector", connector);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("accepts", accepts);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("deleted", isDeleted);
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task AddSettingAsync(PostgresTestDatabase database, Guid agencyId, string value, bool isDeleted)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AgencyConfigurations\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"Key\", \"Value\", \"Locked\", \"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, 'InterfaceCallDrafts', @value, false, 1, now(), @by, @deleted, @row)", connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("value", value);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("deleted", isDeleted);
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The connectors the host registers, from the same wiring the integration tests run on.</summary>
    private sealed class Registry : Suggestions.SuggestionHarness
    {
        public IReadOnlyList<IInterfaceConnector> Connectors => Provider.GetRequiredService<IInterfaceConnectorRegistry>().All;
    }
}
