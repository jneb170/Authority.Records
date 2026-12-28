using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Post-MVP item 5, PR 3, on a real PostgreSQL: <c>AddArrestCustody</c> applied to a database that holds arrests leaves them as they
/// were, so the image before it still writes one; one custody record per arrest, which goes when the arrest does; and the list's two
/// filters run there and find whom the rules name.
/// </summary>
public sealed class PostgresArrestCustodyTests
{
    private const string Before = "CourtOrderLineInvolvements";
    private static readonly DateTime ArrestedAt = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);

    private static async Task<Arrest> ArrestAsync(PostgresTestDatabase database, string number, bool felony = false)
    {
        var name = new Name(database.TenantId, database.AgencyId, NameTypes.Person, $"HELD{number}", "PAT", null, null, null,
            new DateTime(1980, 1, 1), null, null, null, null, null, null, null, null, null, null, null, true, null);
        var arrest = new Arrest(database.TenantId, database.AgencyId, name.Id,
            AgencyLocalTime.FromUtc(ArrestedAt, AgencyTimeZone.FromConfigValue("America/Chicago")), false, number, null);
        await using var db = database.CreateAppContext();
        db.AddRange(name, arrest);
        if (felony)
        {
            var charge = Charge.FromDpsList(database.TenantId, database.AgencyId, $"9996{number[^4..]}", $"OFFENSE {number}", "PC", "31.03",
                OffenseLevel.StateJailFelony, 1, new DateOnly(2020, 1, 1));
            db.AddRange(charge, new ArrestChargeLink(database.TenantId, arrest.Id, charge.Id, Guid.NewGuid(), 1));
        }
        await db.SaveChangesAsync();
        return arrest;
    }

    private static async Task RecordAsync(PostgresTestDatabase database, Arrest arrest, ArrestCustodyEntry entry)
    {
        var custody = new ArrestCustody(database.TenantId, database.AgencyId, arrest.Id);
        Assert.True(custody.Set(entry, ArrestedAt, ArrestedAt.AddDays(3), Guid.NewGuid()));
        await using var db = database.CreateAppContext();
        db.Add(custody);
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task The_migration_changes_no_table_there_was_and_one_record_goes_with_its_arrest()
    {
        using var database = new PostgresTestDatabase();
        const string columns = "SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'public' AND table_name <> 'ArrestCustodies' ORDER BY 1";
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Before);
        var before = database.Query(columns);
        // To this migration and no further: what a later one adds is its own test's.
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync("AddArrestCustody");
        // What the image before it writes is what it wrote.
        Assert.Equal(before, database.Query(columns));
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();

        var arrest = await ArrestAsync(database, "A26-0931");
        await RecordAsync(database, arrest, new(ArrestCustodyAnswers.Jail, BookedAtUtc: ArrestedAt.AddHours(1), ForeignNational: false));
        await using (var db = database.CreateAppContext())
        {
            var stored = await db.ArrestCustodies.SingleAsync();
            Assert.Equal((ArrestCustodyAnswers.Jail, ArrestedAt.AddHours(1), false), (stored.Answer, stored.Entry.BookedAtUtc, stored.ForeignNational));
        }
        // Two first saves at once: the second is a conflict to read again, not a fault.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RecordAsync(database, arrest, new(ArrestCustodyAnswers.Hospital)));

        database.Query($"DELETE FROM \"Arrests\" WHERE \"Id\" = '{arrest.Id}'");
        Assert.Equal(["0"], database.Query("SELECT count(*)::text FROM \"ArrestCustodies\""));
    }

    [PostgresFact]
    public async Task The_two_filters_run_there_and_find_whom_the_rules_name()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        Arrest unanswered = await ArrestAsync(database, "A26-0941"), felony = await ArrestAsync(database, "A26-0942", felony: true),
            seen = await ArrestAsync(database, "A26-0943"), cited = await ArrestAsync(database, "A26-0944"), hospital = await ArrestAsync(database, "A26-0945"),
            noInstant = await ArrestAsync(database, "A26-0946"), found = await ArrestAsync(database, "A26-0947"), seenThenHospital = await ArrestAsync(database, "A26-0948"),
            letGo = await ArrestAsync(database, "A26-0949");
        await RecordAsync(database, felony, new(ArrestCustodyAnswers.Jail));
        await RecordAsync(database, seen, new(ArrestCustodyAnswers.Jail, MagistrateAtUtc: ArrestedAt.AddHours(9)));
        await RecordAsync(database, cited, new(ArrestCustodyAnswers.CitedAndReleased));
        await RecordAsync(database, hospital, new(ArrestCustodyAnswers.Hospital));
        await RecordAsync(database, noInstant, new(ArrestCustodyAnswers.Jail));
        await RecordAsync(database, found, new(ArrestCustodyAnswers.Jail, MagistrateAtUtc: ArrestedAt.AddHours(9), ProbableCauseAtUtc: ArrestedAt.AddHours(9)));
        await RecordAsync(database, seenThenHospital, new(ArrestCustodyAnswers.Hospital, MagistrateAtUtc: ArrestedAt.AddHours(9)));
        await RecordAsync(database, letGo, new(ArrestCustodyAnswers.Hospital, MedicalReleaseAtUtc: ArrestedAt.AddHours(10), MagistrateAtUtc: ArrestedAt.AddHours(12)));
        database.Query($"UPDATE \"Arrests\" SET \"ArrestedAtUtc\" = NULL WHERE \"Id\" = '{noInstant.Id}'");

        async Task<HashSet<Guid>> AskAsync(bool past, double hours)
        {
            await using var db = database.CreateAppContext();
            var now = ArrestedAt.AddHours(hours);
            return (await (past ? await ArrestsHeld.PastALimitAsync(db, now, default) : await ArrestsHeld.MagistrateDueAsync(db, now, default)).ToListAsync()).ToHashSet();
        }

        Assert.Empty(await AskAsync(past: false, 23.9));
        Assert.Equal(new HashSet<Guid> { unanswered.Id, felony.Id, hospital.Id, noInstant.Id }, await AskAsync(past: false, 24));
        Assert.Empty(await AskAsync(past: true, 24));
        // A magistrate who saw the person and found no probable cause does not stop the release limit; one who found it does.
        Assert.Equal(new HashSet<Guid> { unanswered.Id, noInstant.Id, seen.Id, seenThenHospital.Id }, await AskAsync(past: true, 24.1));
        Assert.Equal(new HashSet<Guid> { unanswered.Id, noInstant.Id, seen.Id, seenThenHospital.Id, letGo.Id }, await AskAsync(past: true, 34.1));
        Assert.Equal(new HashSet<Guid> { unanswered.Id, felony.Id, hospital.Id, noInstant.Id, seen.Id, seenThenHospital.Id, letGo.Id }, await AskAsync(past: true, 48.1));
        // Eight days on, nobody asks any more about the one that was never answered.
        Assert.Equal(new HashSet<Guid> { felony.Id, hospital.Id, noInstant.Id, seen.Id, seenThenHospital.Id, letGo.Id }, await AskAsync(past: true, 192));
    }
}
