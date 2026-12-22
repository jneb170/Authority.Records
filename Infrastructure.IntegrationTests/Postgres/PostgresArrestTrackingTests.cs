using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Post-MVP item 5, PR 1, on a real PostgreSQL: <c>AddArrestChargeLinesAndTracking</c> applied to a database that holds an
/// arrest's charges keeps them, as one count each with no place; the image before it still links a charge on the migrated
/// database; and the tracking numbers' unique index and cascades hold there.
/// </summary>
public sealed class PostgresArrestTrackingTests
{
    private const string Before = "AddInterfaceMessageProcessAgain";

    [PostgresFact]
    public async Task The_migration_keeps_the_charges_there_and_the_image_before_it_still_links_one()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);
        // As that image writes a link: every column it knows, read from its own table.
        var columns = string.Join(", ", database.Query("SELECT quote_ident(column_name) FROM information_schema.columns WHERE table_name = 'ArrestChargeLinks' ORDER BY ordinal_position"));
        Assert.DoesNotContain("Counts", columns);
        Guid arrest = Guid.NewGuid(), charge = Guid.NewGuid(), linkedBefore = OldLink(), linkedAfter = Guid.Empty;

        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        linkedAfter = OldLink();

        foreach (var id in new[] { linkedBefore, linkedAfter })
        {
            await using var db = database.CreateAppContext();
            var line = await db.ArrestChargeLinks.IgnoreQueryFilters().SingleAsync(l => l.Id == id);
            Assert.Equal((arrest, 1, null, null, null), (line.ArrestId, line.Counts, line.Sequence, line.OffenseDate, line.FamilyViolence));
        }

        Guid OldLink()
        {
            var id = Guid.NewGuid();
            var values = columns.Split(", ").Select(c => c.Trim('"') switch
            {
                "Id" => $"'{id}'",
                "JurisdictionId" => $"'{database.TenantId}'",
                "ArrestId" => $"'{arrest}'",
                "ChargeId" => $"'{charge}'",
                "LinkedAtUtc" or "CreatedAt" => "now()",
                "LinkedByUserId" or "CreatedBy" => $"'{Guid.NewGuid()}'",
                "Version" => "0",
                "IsDeleted" => "false",
                "RowVersion" => "'\\x01'::bytea",
                "ModifiedAt" or "ModifiedBy" => "NULL",
                var other => throw new InvalidOperationException($"The old image writes {other} too: say what."),
            });
            database.Query($"INSERT INTO \"ArrestChargeLinks\" ({columns}) VALUES ({string.Join(", ", values)})");
            return id;
        }
    }

    [PostgresFact]
    public async Task Suffixes_trade_places_in_one_save_and_go_with_their_line_and_their_arrest()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var user = Guid.NewGuid();
        var rules = StateProfile.FromConfigValue("TX").ArrestTracking;
        var name = new Name(database.TenantId, database.AgencyId, NameTypes.Person, "TRACKED", "PAT", null, null, null,
            new DateTime(1980, 1, 1), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var arrest = new Arrest(database.TenantId, database.AgencyId, name.Id, new DateTime(2026, 6, 15, 12, 0, 0), "A26-0921", null);
        ArrestChargeLink first = new(database.TenantId, arrest.Id, Guid.NewGuid(), user, 1), second = new(database.TenantId, arrest.Id, Guid.NewGuid(), user, 2);
        var numbers = new ArrestTracking(database.TenantId, database.AgencyId, arrest.Id);
        numbers.Set("118", "123456789X", "5123456", [first, second], [(first.Id, ["A001"]), (second.Id, ["A002"])], rules, user);
        await using (var db = database.CreateAppContext())
        {
            db.AddRange(name, arrest, first, second, numbers);
            await db.SaveChangesAsync();
        }

        await using (var db = database.CreateAppContext())
        {
            var stored = await db.ArrestTrackings.SingleAsync();
            Assert.True(stored.Set("118", "123456789X", "5123456", [first, second], [(first.Id, ["A002"]), (second.Id, ["A001"])], rules, user));
            await db.SaveChangesAsync();
        }
        Assert.Equal([$"{first.Id} A002", $"{second.Id} A001"], database.Query("SELECT \"ArrestChargeLinkId\"::text || ' ' || \"Suffix\" FROM \"ArrestChargeSuffixes\" ORDER BY \"Suffix\" DESC"));

        // One set of numbers per arrest, whoever saves first: the other is a conflict to read again, not a fault.
        await using (var db = database.CreateAppContext())
        {
            db.Add(new ArrestTracking(database.TenantId, database.AgencyId, arrest.Id));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }
        // So is a suffix another save has just given to a charge, and one for a charge another save has just taken off.
        ArrestChargeLink third = new(database.TenantId, arrest.Id, Guid.NewGuid(), user, 3), gone = new(database.TenantId, arrest.Id, Guid.NewGuid(), user, 4);
        await using (var db = database.CreateAppContext())
        {
            db.Add(third);
            await db.SaveChangesAsync();
        }
        foreach (var (line, suffix) in new[] { (third, "A003"), (gone, "A004") })
        {
            await using var db = database.CreateAppContext();
            var stored = await db.ArrestTrackings.SingleAsync();
            // As they stood when this save read them, before the other's.
            Assert.True(stored.Set("118", "123456789X", "5123456", [first, second, line], [(first.Id, ["A002"]), (second.Id, ["A001"]), (line.Id, [suffix])], rules, user));
            if (line == third)
                database.Query($"INSERT INTO \"ArrestChargeSuffixes\" (\"Id\", \"ArrestTrackingId\", \"ArrestChargeLinkId\", \"Suffix\") VALUES ('{Guid.NewGuid()}', '{stored.Id}', '{second.Id}', 'A003')");
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }

        database.Query($"DELETE FROM \"ArrestChargeLinks\" WHERE \"Id\" = '{first.Id}'");
        Assert.Equal(["A001", "A003"], database.Query("SELECT \"Suffix\" FROM \"ArrestChargeSuffixes\" ORDER BY \"Suffix\""));
        database.Query($"DELETE FROM \"ArrestTrackings\" WHERE \"ArrestId\" = '{arrest.Id}'");
        Assert.Equal(["0"], database.Query("SELECT count(*)::text FROM \"ArrestChargeSuffixes\""));
    }
}
