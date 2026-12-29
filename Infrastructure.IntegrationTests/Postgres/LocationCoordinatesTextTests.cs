using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations.Postgres;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The migration of roadmap 1.12 PR 10 on a real PostgreSQL: the text of a location's coordinates leaves the model while its column stays, and what has no
/// numbers beside it is copied to a column of its own. Several merges deploy together and a deploy can be rolled back, so the image before it has to go on
/// working on the new schema, and this one on the rows that image writes.
/// </summary>
public sealed class LocationCoordinatesTextTests : IDisposable
{
    private const string TheMigration = nameof(LocationLegacyCoordinatesText);

    private static readonly string[] Tables = ["Locations", "LocationReadModels"];

    private readonly PostgresTestDatabase? _database;

    public LocationCoordinatesTextTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var db = _database.CreateAppContext();
            var all = db.Database.GetMigrations().ToList();
            db.GetInfrastructure().GetRequiredService<IMigrator>().Migrate(all[all.FindIndex(m => m.EndsWith(TheMigration, StringComparison.Ordinal)) - 1]);
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task Text_with_no_numbers_beside_it_is_copied_and_nothing_else_of_a_location_changes()
    {
        var unread = AsThePreviousImageWrites("'33.02, -96.699'");
        var flagged = AsThePreviousImageWrites("'past the 2nd gate'", ("CoordinatesUnreadable", "true"));
        var verified = AsThePreviousImageWrites("'by the water tower'",
            ("CoordinatesUnreadable", "true"), ("VerificationStatus", "'Verified'"), ("VerifiedAtUtc", "'2026-12-20T15:00:00Z'"), ("VerifiedByUserId", $"'{Guid.NewGuid()}'"));
        var deleted = AsThePreviousImageWrites("'old mill road'", ("IsDeleted", "true"));
        var read = AsThePreviousImageWrites("'33.0198,-96.6989'", ("Latitude", "33.0198"), ("Longitude", "-96.6989"), ("CoordinateSource", "'Legacy'"));
        var disagreeing = AsThePreviousImageWrites("'32.7767, -96.797'", ("Latitude", "33.0198"), ("Longitude", "-96.6989"), ("CoordinateSource", "'Gps'"));
        var blank = AsThePreviousImageWrites("E' \\t\\n '");
        var none = AsThePreviousImageWrites("NULL");
        var before = Rows();

        await MigrateAsync();

        foreach (var table in Tables)
        {
            Assert.Equal("33.02, -96.699", LegacyText(table, unread));
            Assert.Equal("past the 2nd gate", LegacyText(table, flagged));
            Assert.Equal("by the water tower", LegacyText(table, verified));
            Assert.Equal("old mill road", LegacyText(table, deleted));
            foreach (var id in new[] { read, disagreeing, blank, none })
                Assert.Null(LegacyText(table, id));
        }
        // The old column is there with all it held, and what a person verified is as they left it, at the version they read.
        Assert.Equal(before, Rows());
        Assert.Equal(["0"], Database.Query("SELECT count(*)::text FROM \"AuditTrailEntries\""));

        // Run again, it changes nothing: not over text that is there, whatever the old column says, and none beside a point.
        await FillAsync();
        foreach (var table in Tables)
            Database.Query($"UPDATE \"{table}\" SET \"LegacyCoordinatesText\" = 'past the 3rd gate' WHERE \"Id\" = '{flagged}'");
        var filled = Rows("LegacyCoordinatesText");
        foreach (var table in Tables)
            Database.Query(LocationLegacyCoordinatesText.CopyInto(table));
        Assert.Equal(filled, Rows("LegacyCoordinatesText"));

        // What is left is what no program could read.
        await using var db = Database.CreateAppContext();
        var stored = await db.Locations.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(l => l.Id);
        Assert.Equal((33.02, -96.699, CoordinateSources.Legacy, null, false), Point(stored[unread]));
        Assert.Equal((null, null, null, "past the 3rd gate", true), Point(stored[flagged]));
        Assert.Equal((null, null, null, "old mill road", true), Point(stored[deleted]));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, null, false), Point(stored[disagreeing]));
        Assert.Equal((LocationVerificationStatuses.Verified, "by the water tower"), (stored[verified].VerificationStatus, stored[verified].LegacyCoordinatesText));
    }

    /// <summary>
    /// A rollback puts the image before this one back on the new schema, and going forward again brings this one back. No test runs an older image, so
    /// SQL that names the columns it knew stands in for it.
    /// </summary>
    [PostgresFact]
    public async Task The_previous_image_and_this_one_work_on_the_same_rows_and_neither_loses_the_others_text()
    {
        await MigrateAsync();
        await using (var db = Database.CreateAppContext())
        {
            await db.Database.MigrateAsync();
            await PostgresDatabaseStartup.RequireTheModelsTablesAsync(db, Database.Name);
        }
        var words = AsThePreviousImageWrites("'past the 2nd gate'", ("CoordinatesUnreadable", "true"));
        var point = AsThePreviousImageWrites("'33.0198,-96.6989'", ("Latitude", "33.0198"), ("Longitude", "-96.6989"), ("CoordinateSource", "'MapPin'"));

        // This model reads both, and its save says nothing of a column it does not know.
        await using (var db = Database.CreateAppContext())
        {
            var editor = new Editor(Guid.NewGuid());
            var stored = await db.Locations.ToDictionaryAsync(l => l.Id);
            Assert.Equal((33.0198, -96.6989, CoordinateSources.MapPin, null, false), Point(stored[point]));
            stored[words].Save(new LocationContent { StreetAddress = "Gate Rd", City = "Plano", Latitude = 33.05, Longitude = -96.75 }, editor);
            stored[point].Save(new LocationContent { StreetAddress = "K", City = "Plano", Latitude = 32.7767, Longitude = -96.797 }, editor);
            await db.SaveChangesAsync();
        }
        Assert.Equal("past the 2nd gate", OldText("Locations", words));
        Assert.Equal("33.0198,-96.6989", OldText("Locations", point));

        // What this one adds leaves the old column empty, which the older image reads as no text.
        var added = new LocationFactory().Create(Database.TenantId, new LocationContent { StreetAddress = "Elm", City = "Plano", Latitude = 33.02, Longitude = -96.699 });
        await using (var db = Database.CreateAppContext())
        {
            db.Locations.Add(added);
            await db.SaveChangesAsync();
            db.LocationReadModels.Add(LocationReadModel.From(added));
            await db.SaveChangesAsync();
        }
        foreach (var table in Tables)
            Assert.Null(OldText(table, added.Id));

        // The step before a rollback without the snapshot, as the specification gives it ("PR 10", the rollback floor): the text is what this image knows.
        var unread = AsThePreviousImageWrites("'by the bridge'", ("LegacyCoordinatesText", "'by the bridge'"));
        var cleared = AsThePreviousImageWrites("'32.7767,-96.797'");
        foreach (var table in Tables)
        {
            Database.Query($"""UPDATE "{table}" SET "Coordinates" = CASE WHEN "Latitude" IS NULL THEN "LegacyCoordinatesText" ELSE "Latitude"::text || ',' || "Longitude"::text END""");
            Assert.Equal("by the bridge", OldText(table, unread));
            Assert.Null(OldText(table, cleared));
            Assert.Equal(GeoCoordinates.Text(33.02, -96.699), OldText(table, added.Id));
        }
        Assert.Equal(GeoCoordinates.Text(33.05, -96.75), OldText("Locations", words));
    }

    private async Task MigrateAsync()
    {
        await using var db = Database.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(TheMigration);
    }

    private async Task FillAsync()
    {
        await using var db = Database.CreateAppContext();
        await db.Database.MigrateAsync();
        Assert.Equal(0, (await LocationCoordinatesBackfill.RunAsync(db, NullLogger.Instance, batchSize: 2)).Failed);
    }

    private static (double?, double?, string?, string?, bool) Point(Location l) =>
        (l.Latitude, l.Longitude, l.CoordinateSource, l.LegacyCoordinatesText, l.CoordinatesUnreadable);

    private string? OldText(string table, Guid id) => Assert.Single(Database.Query($"SELECT \"Coordinates\" FROM \"{table}\" WHERE \"Id\" = '{id}'"));

    private string? LegacyText(string table, Guid id) => Assert.Single(Database.Query($"SELECT \"LegacyCoordinatesText\" FROM \"{table}\" WHERE \"Id\" = '{id}'"));

    /// <summary>Every row of the two tables as it is, less the new column; or that column alone.</summary>
    private string Rows(string? only = null) => string.Join('\n', Tables.SelectMany(table => Database.Query(only is null
        ? $"SELECT (to_jsonb(t) - 'LegacyCoordinatesText')::text FROM \"{table}\" t ORDER BY \"Id\""
        : $"SELECT concat(\"Id\", '|', \"{only}\") FROM \"{table}\" ORDER BY \"Id\"")));

    /// <summary>
    /// A location and its row as the image before this one adds them: the columns that take no value by themselves, the text, and what
    /// <paramref name="more"/> gives, each a column that image knew.
    /// </summary>
    private Guid AsThePreviousImageWrites(string text, params (string Column, string Value)[] more)
    {
        var id = Guid.NewGuid();
        foreach (var table in Tables)
        {
            var known = Database.Query($"SELECT column_name FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = '{table}'").ToHashSet();
            var values = Database.Query(
                    "SELECT column_name || '|' || data_type FROM information_schema.columns " +
                    $"WHERE table_schema = current_schema() AND table_name = '{table}' AND is_nullable = 'NO' AND column_default IS NULL AND is_identity = 'NO'")
                .Select(c => c!.Split('|')).ToDictionary(c => c[0], c => c[1] switch
                {
                    "uuid" => $"'{Guid.NewGuid()}'",
                    "boolean" => "false",
                    "integer" or "bigint" => "0",
                    "bytea" => "'\\x00'",
                    var type when type.StartsWith("timestamp", StringComparison.Ordinal) => "now()",
                    _ => "'K'",
                });
            Assert.DoesNotContain("LegacyCoordinatesText", values.Keys);
            (values["Id"], values["JurisdictionId"], values["Coordinates"]) = ($"'{id}'", $"'{Database.TenantId}'", text);
            foreach (var (column, value) in more.Where(m => known.Contains(m.Column)))
                values[column] = value;
            Database.Query($"INSERT INTO \"{table}\" ({string.Join(", ", values.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", values.Values)})");
        }
        return id;
    }

    private sealed class Editor(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
