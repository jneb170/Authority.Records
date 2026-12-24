using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The data step of <c>PrintSectionsAsExclusions</c> (#424, option 3), on a real PostgreSQL: a database at the migration
/// before it holds print-section lists agencies kept; the migration moves each live list to its key of sections left out,
/// with the value <see cref="LegacyPrintSectionSettings.LeftOut"/> gives (Property, added by #424, is never left out),
/// writes an audit row for each, and leaves every other row as it is. Running its SQL again changes nothing, and a new
/// database gets no row.
/// </summary>
public sealed class PrintSectionsAsExclusionsTests
{
    private const string Before = "AddCitationCorrections";
    private const string Migration = "PrintSectionsAsExclusions";

    /// <summary>Stored kept lists, with the value each must move to.</summary>
    private static readonly (string Key, string Kept, string LeftOut)[] Cases =
    [
        ("IncidentPrintSections", "persons,offenses", "narratives,links,case"),
        ("ArrestPrintSections", "none", "photo,charges,incidents,narratives"),
        ("CasePrintSections", "tasks,screening", "activities,filings"),
        // Every section there was before #424: none left out, so Property prints too.
        ("IncidentPrintSections", "persons,offenses,narratives,links,case", "none"),
        // Saved after #424: Property kept or not, it is never left out.
        ("IncidentPrintSections", "property,narratives", "persons,offenses,links,case"),
        ("IncidentPrintSections", "persons,offenses,narratives,links", "case"),
        // Nothing kept: every section there was before #424 is left out, and Property prints.
        ("IncidentPrintSections", "None", "persons,offenses,narratives,links,case"),
        // As the reader parses it: trimmed, any case, blank entries skipped, repeats once.
        ("IncidentPrintSections", " Narratives ,\tPERSONS,,persons ", "offenses,links,case"),
        ("ArrestPrintSections", "PHOTO,charges,incidents,narratives", "none"),
        // Refused by the old reader, which then printed every section: none left out.
        ("IncidentPrintSections", "weather", "none"),
        ("IncidentPrintSections", "none,persons", "none"),
        ("CasePrintSections", " , ", "none"),
        ("CasePrintSections", "", "none"),
        // Letters only the database's locale folds to ASCII (a Kelvin sign, a dotted capital I): the reader matched ASCII
        // case only and refused them, so they print every section rather than read as a kept list.
        ("IncidentPrintSections", "persons,lin\u212As", "none"),
        ("ArrestPrintSections", "\u0130NCIDENTS", "none"),
        // A no-break space the reader trimmed but the SQL does not: refused, so every section prints.
        ("CasePrintSections", "tasks\u00A0", "none"),
        ("ArrestPrintSections", "photo", "charges,incidents,narratives"),
    ];

    [PostgresFact]
    public async Task The_upgrade_stores_each_kept_list_as_the_sections_left_out_and_audits_each()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);

        var moved = new List<(Guid Id, Guid Agency, string Key, string Kept, string LeftOut)>();
        foreach (var (key, kept, leftOut) in Cases)
        {
            var agency = Guid.NewGuid();
            moved.Add((await AddSettingAsync(database, agency, key, kept), agency, key, kept, leftOut));
        }

        // An agency with lists for all three reports, read back through the application below.
        var agencyA = Guid.NewGuid();
        var incidentA = await AddSettingAsync(database, agencyA, "IncidentPrintSections", "persons,offenses");
        var arrestA = await AddSettingAsync(database, agencyA, "ArrestPrintSections", "photo,narratives");
        var caseA = await AddSettingAsync(database, agencyA, "CasePrintSections", "none");
        var otherA = await AddSettingAsync(database, agencyA, ConfigurationKeys.ExportMaxRows, "2500");
        // Reset to the default (soft deleted): every section under either key, so it stays as it is.
        var reset = await AddSettingAsync(database, Guid.NewGuid(), "IncidentPrintSections", "persons", isDeleted: true);
        // An agency that already has the new key keeps both rows as they are.
        var both = Guid.NewGuid();
        var bothOld = await AddSettingAsync(database, both, "IncidentPrintSections", "persons");
        var bothNew = await AddSettingAsync(database, both, ConfigurationKeys.IncidentPrintSectionsOff, "links");

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        foreach (var m in moved)
        {
            var legacy = LegacyPrintSectionSettings.Find(m.Key)!;
            Assert.Equal((legacy.NewKey, m.LeftOut), Stored(database, m.Id));
            // The SQL gives what the application's own conversion gives, except where the reader trimmed a space the SQL
            // does not, and then the SQL leaves none out: every section prints, never the reverse of what was kept.
            var converted = LegacyPrintSectionSettings.LeftOut(legacy, m.Kept) ?? PrintSections.None;
            Assert.True(converted == m.LeftOut || (m.Kept.Contains('\u00A0') && m.LeftOut == PrintSections.None), m.Kept);
        }
        // A change at the row's next version, as a change on the settings page is.
        Assert.Equal("3", database.Query($"SELECT \"Version\"::text FROM \"AgencyConfigurations\" WHERE \"Id\" = '{incidentA}'").Single());
        Assert.Equal("3", database.Query($"SELECT \"AggregateVersion\"::text FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{incidentA}'").Single());
        Assert.Equal("2", database.Query($"SELECT \"Version\"::text FROM \"AgencyConfigurations\" WHERE \"Id\" = '{bothOld}'").Single());
        Assert.Equal((ConfigurationKeys.IncidentPrintSectionsOff, "narratives,links,case"), Stored(database, incidentA));
        Assert.Equal((ConfigurationKeys.ArrestPrintSectionsOff, "charges,incidents"), Stored(database, arrestA));
        Assert.Equal((ConfigurationKeys.CasePrintSectionsOff, "screening,activities,tasks,filings"), Stored(database, caseA));
        Assert.Equal((ConfigurationKeys.ExportMaxRows, "2500"), Stored(database, otherA));
        Assert.Equal(("IncidentPrintSections", "persons"), Stored(database, reset));
        Assert.Equal(("IncidentPrintSections", "persons"), Stored(database, bothOld));
        Assert.Equal((ConfigurationKeys.IncidentPrintSectionsOff, "links"), Stored(database, bothNew));

        // The application prints what each list kept, Property, which no list could keep before #424, and the sections added
        // since (Attachments, roadmap 1.8 PR 7a; family violence, post-MVP item 7): a stored list says what is left out, so a later section prints.
        await using (var db = database.CreateAppContext())
        {
            var settings = await PrintSettings.ReadAsync(db, new NoDirectory(), agencyA, default);
            Assert.Equal([PrintSections.Persons, PrintSections.Offenses, PrintSections.FamilyViolence, PrintSections.Property, PrintSections.Attachments],
                settings.IncidentSections);
            Assert.Equal([PrintSections.Photo, PrintSections.Narratives, PrintSections.Attachments], settings.ArrestSections);
            Assert.Equal([PrintSections.Attachments], settings.CaseSections);
        }

        // One audit row for each row moved, in its agency, shaped as a change on the Agency Settings page is.
        var audited = database.Query(
            "SELECT \"AggregateId\"::text FROM \"AuditTrailEntries\" WHERE \"EventType\" = 'AgencyConfigurationSet' ORDER BY 1");
        Assert.Equal(
            moved.Select(m => m.Id).Concat([incidentA, arrestA, caseA]).Select(id => id.ToString()).Order(StringComparer.Ordinal),
            audited);
        Assert.Equal("0", database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\" WHERE \"EventType\" <> 'AgencyConfigurationSet'").Single());
        var row = database.Query(
            "SELECT \"RecordType\" || '|' || \"ActionType\" || '|' || \"Severity\" || '|' || \"Category\" || '|' || \"Outcome\" || '|' || \"Source\" || '|' || " +
            "\"AgencyId\"::text || '|' || \"JurisdictionId\"::text || '|' || coalesce(\"UserId\"::text, 'nobody') || '|' || \"UserDisplayName\" " +
            $"FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{incidentA}'").Single();
        Assert.Equal($"Configuration|Updated|Warning|Change|Succeeded|System|{agencyA}|{database.TenantId}|nobody|System", row);
        var message = database.Query($"SELECT \"Message\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{incidentA}'").Single()!;
        Assert.Equal(
            "Configuration IncidentPrintSectionsOff set to \"narratives,links,case\" (the sections left out), replacing IncidentPrintSections " +
            "(the sections kept), so a section added later prints by default. Was \"persons,offenses\".", message);
        var payload = JsonDocument.Parse(database.Query($"SELECT \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{incidentA}'").Single()!).RootElement;
        Assert.Equal(ConfigurationKeys.IncidentPrintSectionsOff, payload.GetProperty("Key").GetString());
        Assert.Equal("narratives,links,case", payload.GetProperty("Value").GetString());
        Assert.Equal("IncidentPrintSections", payload.GetProperty("PreviousKey").GetString());
        Assert.Equal("persons,offenses", payload.GetProperty("PreviousValue").GetString());
        Assert.Equal(agencyA.ToString(), payload.GetProperty("AgencyId").GetString());
    }

    [PostgresFact]
    public async Task A_long_refused_list_is_audited_within_the_message_column()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);
        // The column holds 500 characters; the message quotes the old value, so it is cut to fit the 512 of the log.
        var id = await AddSettingAsync(database, Guid.NewGuid(), "CasePrintSections", "\"" + new string('x', 498) + "\"");

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        Assert.Equal((ConfigurationKeys.CasePrintSectionsOff, PrintSections.None), Stored(database, id));
        var message = database.Query($"SELECT \"Message\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{id}'").Single()!;
        Assert.Equal(512, message.Length);
        Assert.EndsWith("...", message);
        var payload = JsonDocument.Parse(database.Query($"SELECT \"Payload\" FROM \"AuditTrailEntries\" WHERE \"AggregateId\" = '{id}'").Single()!).RootElement;
        Assert.Equal("\"" + new string('x', 498) + "\"", payload.GetProperty("PreviousValue").GetString());
    }

    [PostgresFact]
    public async Task Running_the_step_again_changes_nothing()
    {
        using var database = new PostgresTestDatabase();
        await MigrateToAsync(database, Before);
        var agency = Guid.NewGuid();
        var incident = await AddSettingAsync(database, agency, "IncidentPrintSections", "persons,narratives");
        var arrest = await AddSettingAsync(database, agency, "ArrestPrintSections", "bogus");
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var settings = Snapshot(database);
        var audit = AuditRows(database);
        Assert.Equal(2, audit.Count);

        await using (var db = database.CreateAppContext())
        {
            foreach (var sql in StepSql(db))
                await ExecuteAsync(database, sql);
        }

        Assert.Equal(settings, Snapshot(database));
        Assert.Equal(audit, AuditRows(database));
        Assert.Equal((ConfigurationKeys.IncidentPrintSectionsOff, "offenses,links,case"), Stored(database, incident));
        Assert.Equal((ConfigurationKeys.ArrestPrintSectionsOff, PrintSections.None), Stored(database, arrest));
    }

    [PostgresFact]
    public async Task A_new_database_gets_no_setting_and_no_audit_row()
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

    /// <summary>The migration's own SQL, as it ran: the audit statement, then the conversion.</summary>
    private static IReadOnlyList<string> StepSql(DbContext db)
    {
        var migrations = db.GetService<IMigrationsAssembly>();
        var (_, type) = migrations.Migrations.Single(m => m.Key.EndsWith("_" + Migration, StringComparison.Ordinal));
        var sql = migrations.CreateMigration(type, db.Database.ProviderName!).UpOperations.OfType<SqlOperation>().Select(o => o.Sql).ToList();
        Assert.Equal(2, sql.Count);
        Assert.StartsWith("INSERT INTO \"AuditTrailEntries\"", sql[0].TrimStart());
        Assert.StartsWith("UPDATE \"AgencyConfigurations\"", sql[1].TrimStart());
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

    private static async Task<Guid> AddSettingAsync(PostgresTestDatabase database, Guid agencyId, string key, string value, bool isDeleted = false)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO \"AgencyConfigurations\" (\"Id\", \"JurisdictionId\", \"AgencyId\", \"Key\", \"Value\", \"Version\", \"CreatedAt\", \"CreatedBy\", \"IsDeleted\", \"RowVersion\") " +
            "VALUES (@id, @jurisdiction, @agency, @key, @value, 2, now(), @by, @deleted, @row)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("jurisdiction", database.TenantId);
        command.Parameters.AddWithValue("agency", agencyId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("value", value);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        command.Parameters.AddWithValue("deleted", isDeleted);
        command.Parameters.AddWithValue("row", Guid.NewGuid().ToByteArray());
        await command.ExecuteNonQueryAsync();
        return id;
    }

    private static (string Key, string Value) Stored(PostgresTestDatabase database, Guid id)
    {
        var row = database.Query($"SELECT \"Key\" || '|' || \"Value\" FROM \"AgencyConfigurations\" WHERE \"Id\" = '{id}'").Single()!;
        var bar = row.IndexOf('|');
        return (row[..bar], row[(bar + 1)..]);
    }

    private static List<string?> Snapshot(PostgresTestDatabase database) => database.Query(
        "SELECT \"Id\"::text || '|' || \"Key\" || '|' || \"Value\" || '|' || \"IsDeleted\"::text || '|' || \"Version\"::text " +
        "FROM \"AgencyConfigurations\" ORDER BY \"Id\"");

    private static List<string?> AuditRows(PostgresTestDatabase database) =>
        database.Query("SELECT \"Id\"::text || '|' || \"AggregateId\"::text FROM \"AuditTrailEntries\" ORDER BY \"Id\"");

    private sealed class NoDirectory : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
