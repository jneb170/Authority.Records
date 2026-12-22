using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.9 PR 7 on a real PostgreSQL: <c>AddCitationVehicleLinks</c> applied to a database at the migration before it
/// that holds issued citations with vehicles creates its table and changes no citation row; the citation vehicle indexer's
/// queries then run there (the work query compares the values read with the row, nulls included), its first pass links each
/// citation, its second finds nothing to do, and the citations' rows are still byte for byte what they were.
/// </summary>
public sealed class PostgresCitationVehicleLinkTests
{
    private const string Before = "AddAgencyRoleKindAndNames";

    [PostgresFact]
    public async Task The_migration_adds_the_table_only_and_the_indexer_links_the_citations_already_there()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);
        Assert.Empty(database.Query("SELECT to_regclass('\"CitationVehicleLinks\"')::text WHERE to_regclass('\"CitationVehicleLinks\"') IS NOT NULL"));

        // The model is today's: the columns later migrations add to the citations are there for these inserts alone.
        database.Query("ALTER TABLE \"Citations\" ADD COLUMN \"ClosedAtUtc\" timestamp with time zone, ADD COLUMN \"FromMotorVehicleStop\" boolean");
        Guid withMake, withoutMake, noPlate, draft;
        await using (var app = database.CreateAppContext())
        // The rows alone, through a context with the same model and none of AppDbContext's own steps: those read every
        // restrictable record's tables as they are today, and a table added since (FieldContacts) is not here yet.
        await using (var db = new DbContext(new DbContextOptionsBuilder().UseNpgsql(app.Database.GetConnectionString()).UseModel(app.Model).Options))
        {
            var texas = new PicklistItem(database.TenantId, database.AgencyId, PicklistTypes.State, "TX", "Texas", 1);
            db.Add(texas);
            withMake = Add(db, database, "QZX4417", texas.Id, "Toyota", 2019, issued: true);
            withoutMake = Add(db, database, "KTR2208", texas.Id, null, null, issued: true);
            noPlate = Add(db, database, null, null, null, null, issued: true);
            draft = Add(db, database, "LMN5521", texas.Id, "Ford", 2011, issued: false);
            await db.SaveChangesAsync();
        }
        database.Query("ALTER TABLE \"Citations\" DROP COLUMN \"ClosedAtUtc\", DROP COLUMN \"FromMotorVehicleStop\"");
        var citations = Rows(database, "Citations");
        var vehicles = Rows(database, "CitationVehicles");

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        Assert.Equal(["0"], database.Query("SELECT count(*) FROM \"CitationVehicleLinks\""));
        Assert.Equal(citations, Rows(database, "Citations"));
        Assert.Equal(vehicles, Rows(database, "CitationVehicles"));

        CitationVehicleIndexPass first;
        await using (var db = database.CreateAppContext())
            first = await CitationVehicleIndexer.RunAsync(db, database.TenantId, CancellationToken.None);
        Assert.Equal((2, 2, 1, 0), (first.Linked, first.VehiclesMade, first.NotIndexable, first.Failures.Count));

        Assert.Equal(
            new[] { (withMake, CitationVehicleLinkStates.Linked), (withoutMake, CitationVehicleLinkStates.Linked), (noPlate, CitationVehicleLinkStates.NotIndexable) }
                .Select(x => $"{x.Item1}|{x.Item2}").Order(StringComparer.Ordinal),
            database.Query("SELECT \"CitationId\"::text || '|' || \"State\" FROM \"CitationVehicleLinks\"").Order(StringComparer.Ordinal));
        Assert.Equal(["TOYT"], database.Query("SELECT \"MakeCode\" FROM \"Vehicles\" WHERE \"MakeCode\" IS NOT NULL"));
        Assert.Empty(database.Query($"SELECT 1 FROM \"CitationVehicleLinks\" WHERE \"CitationId\" = '{draft}'"));

        // Nothing changed since: the values read equal the rows, a null equal to a null.
        await using (var db = database.CreateAppContext())
            Assert.Equal(0, (await CitationVehicleIndexer.RunAsync(db, database.TenantId, CancellationToken.None)).Reached);

        Assert.Equal(citations, Rows(database, "Citations"));
        Assert.Equal(vehicles, Rows(database, "CitationVehicles"));
    }

    private static Guid Add(DbContext db, PostgresTestDatabase database,
        string? plate, Guid? state, string? make, int? year, bool issued)
    {
        var citation = new Citation(database.TenantId, database.AgencyId, "Speeding", new DateTime(2026, 10, 14, 9, 30, 0),
            "PG-" + Guid.NewGuid().ToString("N")[..8]);
        db.Add(citation);
        if (issued)
            db.Entry(citation).Property(nameof(Citation.IsIssued)).CurrentValue = true;
        db.Add(new CitationVehicle(database.TenantId, database.AgencyId, citation.Id, plate, state, 2027, year, make,
            null, null, false, false));
        return citation.Id;
    }

    /// <summary>A table's rows, but for the columns later migrations add to the citations.</summary>
    private static List<string?> Rows(PostgresTestDatabase database, string table) =>
        database.Query($"SELECT (to_jsonb(t) - 'ClosedAtUtc' - 'FromMotorVehicleStop')::text FROM \"{table}\" t ORDER BY \"Id\"");
}
