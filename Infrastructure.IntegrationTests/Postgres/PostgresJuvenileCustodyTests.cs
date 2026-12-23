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
/// Post-MVP item 6, PR 1, on a real PostgreSQL: <c>AddJuvenileCustody</c> only adds columns that may be empty, so the custody records
/// there are stand and the image before it still writes one; and the list's juvenile filter runs there and finds whom the rules name.
/// </summary>
public sealed class PostgresJuvenileCustodyTests
{
    private const string Migration = "AddJuvenileCustody";
    private static readonly DateTime ArrestedAt = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);

    private static async Task<Arrest> ArrestAsync(PostgresTestDatabase database, string number, DateTime born)
    {
        var name = new Name(database.TenantId, database.AgencyId, NameTypes.Person, $"HELD{number}", "PAT", null, null, null,
            born, null, null, null, null, null, null, null, null, null, null, null, true, null);
        var arrest = new Arrest(database.TenantId, database.AgencyId, name.Id,
            AgencyLocalTime.FromUtc(ArrestedAt, AgencyTimeZone.FromConfigValue("America/Chicago")), false, number, null);
        await using var db = database.CreateAppContext();
        db.AddRange(name, arrest);
        await db.SaveChangesAsync();
        return arrest;
    }

    private static async Task RecordAsync(PostgresTestDatabase database, Arrest arrest, ArrestCustodyEntry entry, bool juvenile = true)
    {
        var custody = new ArrestCustody(database.TenantId, database.AgencyId, arrest.Id);
        Assert.True(custody.Set(entry, ArrestedAt, ArrestedAt.AddDays(3), Guid.NewGuid(), juvenile));
        await using var db = database.CreateAppContext();
        db.Add(custody);
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task The_migration_only_adds_columns_that_may_be_empty()
    {
        using var database = new PostgresTestDatabase();
        const string columns = "SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'public' ORDER BY 1";
        await using (var db = database.CreateAppContext())
        {
            // The one before it, whichever that is by now.
            var all = db.Database.GetMigrations().ToList();
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith($"_{Migration}", StringComparison.Ordinal)) - 1]);
        }
        var before = database.Query(columns);
        await using (var db = database.CreateAppContext())
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(Migration);

        var after = database.Query(columns);
        Assert.Empty(before.Except(after));
        var added = after.Except(before).ToList();
        Assert.Equal(16, added.Count);
        Assert.All(added, column => Assert.True(column.StartsWith("ArrestCustodies.", StringComparison.Ordinal) && column.EndsWith(" YES", StringComparison.Ordinal), column));
    }

    [PostgresFact]
    public async Task The_juvenile_filter_runs_there_and_finds_whom_the_rules_name()
    {
        using var database = new PostgresTestDatabase();
        await using (var db = database.CreateAppContext())
            await db.Database.MigrateAsync();
        var born = new DateTime(2012, 3, 1);
        Arrest unanswered = await ArrestAsync(database, "A26-0951", born), office = await ArrestAsync(database, "A26-0952", born),
            handled = await ArrestAsync(database, "A26-0953", born), cited = await ArrestAsync(database, "A26-0954", born),
            adult = await ArrestAsync(database, "A26-0955", new DateTime(1980, 1, 1));
        await RecordAsync(database, office, new(ArrestCustodyAnswers.ProcessingOffice, Juvenile: new(ProcessingInAtUtc: ArrestedAt.AddHours(1), ParentToldAtUtc: ArrestedAt.AddHours(1))));
        await RecordAsync(database, handled, new(ArrestCustodyAnswers.ReleasedToAdult, ReleasedAtUtc: ArrestedAt.AddHours(1),
            Juvenile: new(ReleasedToName: "Alex Doe", ReleasedToRelation: JuvenileAdults.Parent, CaseHandling: JuvenileCaseHandlings.Informal, CaseHandledAtUtc: ArrestedAt.AddHours(2))));
        await RecordAsync(database, cited, new(ArrestCustodyAnswers.CitedAndReleased));
        await RecordAsync(database, adult, new(ArrestCustodyAnswers.Jail), juvenile: false);
        database.Query($"UPDATE \"Arrests\" SET \"ArrestedAtUtc\" = NULL WHERE \"Id\" = '{unanswered.Id}'");

        async Task<HashSet<Guid>> AskAsync(double hours, bool pastProcessing = false)
        {
            await using var db = database.CreateAppContext();
            var now = ArrestedAt.AddHours(hours);
            return (await (pastProcessing ? JuvenileCustody.PastProcessingAsync(db, now, default) : JuvenileCustody.NeedingSomeoneAsync(db, now, default))).ToHashSet();
        }

        Assert.Empty(await AskAsync(1.5));
        Assert.Equal([unanswered.Id], await AskAsync(2.1));
        Assert.Equal(new HashSet<Guid> { unanswered.Id, office.Id }, await AskAsync(5));
        Assert.Equal([unanswered.Id], await AskAsync(7, pastProcessing: true));
        Assert.Equal(new HashSet<Guid> { unanswered.Id, office.Id }, await AskAsync(7.1, pastProcessing: true));
        // Eleven days on, the one nobody answered for has its referral left, and the other is still in the office. Long after, only an answer counts.
        Assert.Equal(new HashSet<Guid> { unanswered.Id, office.Id }, await AskAsync(24 * 11));
        Assert.Equal([office.Id], await AskAsync(24 * 30));
    }
}
