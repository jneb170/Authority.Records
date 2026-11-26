using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The behaviour the in-memory SQLite tests cannot show (roadmap 1.6D): the schema PostgreSQL accepts,
/// identity numbering, the concurrency token, timestamp kinds, and sorting. Each test class instance
/// gets its own database. Schemas come from <c>EnsureCreated()</c> until the PostgreSQL migration set
/// exists (the cutover in <c>Documents/specs/1.6D-postgresql.md</c>).
/// </summary>
public sealed class PostgresBehaviorTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresBehaviorTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            // xUnit does not call Dispose when the constructor throws, and a schema PostgreSQL rejects
            // is exactly what these tests exist to catch: drop the database instead of leaving one
            // behind per test on the developer's server.
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private Citation NewCitation(string description, DateTime issueDate, string number) =>
        new(Database.TenantId, Database.AgencyId, description, issueDate, number);

    [PostgresFact]
    public void TheSchema_HasEveryTableOfTheModel()
    {
        using var app = Database.CreateAppContext();

        var expected = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .Where(t => t is not null)
            .Distinct()
            .Count();

        var actual = Database.Query("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'").Single();

        Assert.Equal(expected.ToString(), actual);
    }

    [PostgresFact]
    public void TheDatabase_SortsWithTheEnUsIcuCollation()
    {
        // The locale column is daticulocale on PostgreSQL 15 and 16 and datlocale from 17. Read through
        // jsonb so the test runs on a developer's newer server as well as on the 16 that CI and the demo use.
        var provider = Database.Query(
            "SELECT d.datlocprovider::text || ':' || coalesce(to_jsonb(d)->>'daticulocale', to_jsonb(d)->>'datlocale') " +
            $"FROM pg_database d WHERE d.datname = '{Database.Name}'").Single();

        Assert.Equal("i:en-US", provider);
    }

    [PostgresFact]
    public void EveryFilteredIndex_IsAPartialIndexInTheDatabase()
    {
        using var app = Database.CreateAppContext();

        var filtered = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Where(i => i.GetFilter() is not null)
            .Select(i => i.GetDatabaseName()!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var partial = Database.Query(
                "SELECT c.relname FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indpred IS NOT NULL")
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(filtered);
        Assert.Equal(filtered, partial);
    }

    [PostgresFact]
    public async Task RecordNumbers_StartAtTheSeed_AndIncreaseByOne()
    {
        await using var app = Database.CreateAppContext();

        var first = NewCitation("First", new DateTime(2026, 1, 1), "CT-1");
        var second = NewCitation("Second", new DateTime(2026, 1, 2), "CT-2");

        app.Citations.Add(first);
        await app.SaveChangesAsync();
        app.Citations.Add(second);
        await app.SaveChangesAsync();

        Assert.Equal(10000, first.RecordNumber);
        Assert.Equal(10001, second.RecordNumber);
    }

    [PostgresFact]
    public async Task AStaleRowVersion_IsRefused()
    {
        Guid id;
        await using (var seed = Database.CreateAppContext())
        {
            var citation = NewCitation("Original", new DateTime(2026, 1, 1), "CT-1");
            seed.Citations.Add(citation);
            await seed.SaveChangesAsync();
            id = citation.Id;
        }

        await using var first = Database.CreateAppContext();
        await using var second = Database.CreateAppContext();
        var mine = await first.Citations.SingleAsync(c => c.Id == id);
        var theirs = await second.Citations.SingleAsync(c => c.Id == id);

        first.Entry(mine).Property(c => c.Description).CurrentValue = "Mine";
        await first.SaveChangesAsync();

        second.Entry(theirs).Property(c => c.Description).CurrentValue = "Theirs";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = Database.CreateAppContext();
        Assert.Equal("Mine", (await check.Citations.AsNoTracking().SingleAsync(c => c.Id == id)).Description);
    }

    [PostgresFact]
    public async Task AnInstant_ComesBackAsUtc_AndALocalValueAsUnspecified_WithTheSameDigits()
    {
        // Microsecond precision: PostgreSQL keeps six fractional digits, .NET seven.
        var created = new DateTime(2026, 11, 26, 14, 30, 15, 123, DateTimeKind.Unspecified).AddTicks(4560);
        var issued = new DateTime(2026, 11, 26, 8, 45, 0, DateTimeKind.Unspecified);
        Guid id;

        await using (var write = Database.CreateAppContext())
        {
            var citation = NewCitation("Kinds", issued, "CT-K");
            write.Citations.Add(citation);
            // No audit interceptor in this bare context, so the stamp is set by hand, with the kind
            // every existing caller has used: Unspecified, meaning UTC.
            write.Entry(citation).Property(c => c.CreatedAt).CurrentValue = created;
            await write.SaveChangesAsync();
            id = citation.Id;
        }

        await using var read = Database.CreateAppContext();
        var stored = await read.Citations.AsNoTracking().SingleAsync(c => c.Id == id);

        Assert.Equal(DateTimeKind.Utc, stored.CreatedAt.Kind);
        Assert.Equal(created.Ticks, stored.CreatedAt.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, stored.IssueDate.Kind);
        Assert.Equal(issued.Ticks, stored.IssueDate.Ticks);

        // And the database holds them as the instant and the wall-clock time they are.
        Assert.Equal(
            "2026-11-26 14:30:15.123456",
            Database.Query($"SELECT to_char(\"CreatedAt\" AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') FROM \"Citations\" WHERE \"Id\" = '{id}'").Single());
        Assert.Equal(
            "2026-11-26 08:45:00",
            Database.Query($"SELECT to_char(\"IssueDate\", 'YYYY-MM-DD HH24:MI:SS') FROM \"Citations\" WHERE \"Id\" = '{id}'").Single());
        Assert.Equal(
            new[] { "timestamp with time zone", "timestamp without time zone" },
            Database.Query(
                "SELECT data_type FROM information_schema.columns WHERE table_name = 'Citations' " +
                "AND column_name IN ('CreatedAt', 'IssueDate') ORDER BY column_name").ToArray());
    }

    [PostgresFact]
    public async Task AUtcAndALocalInstant_AreStoredAsTheSameMoment()
    {
        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        Guid utcId, localId;

        await using (var write = Database.CreateAppContext())
        {
            var fromUtc = NewCitation("Utc", new DateTime(2026, 6, 1), "CT-U");
            var fromLocal = NewCitation("Local", new DateTime(2026, 6, 1), "CT-L");
            write.Citations.AddRange(fromUtc, fromLocal);
            write.Entry(fromUtc).Property(c => c.CreatedAt).CurrentValue = utc;
            write.Entry(fromLocal).Property(c => c.CreatedAt).CurrentValue = utc.ToLocalTime();
            await write.SaveChangesAsync();
            (utcId, localId) = (fromUtc.Id, fromLocal.Id);
        }

        await using var read = Database.CreateAppContext();
        var stored = await read.Citations.AsNoTracking()
            .Where(c => c.Id == utcId || c.Id == localId)
            .Select(c => c.CreatedAt)
            .ToListAsync();

        Assert.All(stored, value => Assert.Equal(utc, value));
    }

    [PostgresFact]
    public async Task QueryParameters_OfEitherKind_AreAccepted()
    {
        await using (var write = Database.CreateAppContext())
        {
            var citation = NewCitation("Filtered", new DateTime(2026, 3, 1, 9, 0, 0), "CT-F");
            write.Citations.Add(citation);
            write.Entry(citation).Property(c => c.CreatedAt).CurrentValue = new DateTime(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);
            await write.SaveChangesAsync();
        }

        // What callers pass today: DateTime.UtcNow (Utc), a value built from parts (Unspecified), and a
        // wall-clock bound. Each goes through its column's converter.
        var utcBound = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        var unspecifiedBound = new DateTime(2026, 3, 1, 0, 0, 0);
        var wallClockBound = new DateTime(2026, 3, 1, 12, 0, 0);

        await using var read = Database.CreateAppContext();
        var found = await read.Citations.AsNoTracking()
            .Where(c => c.CreatedAt < utcBound && c.CreatedAt >= unspecifiedBound && c.IssueDate < wallClockBound)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.IssueDate)
            .Select(c => c.Description)
            .ToListAsync();

        Assert.Equal(new[] { "Filtered" }, found);
    }

    [PostgresFact]
    public async Task Text_SortsAsPeopleExpect_NotByCodePoint()
    {
        await using (var write = Database.CreateAppContext())
        {
            var day = new DateTime(2026, 1, 1);
            write.Citations.AddRange(
                NewCitation("baker", day, "CT-1"),
                NewCitation("Adams", day, "CT-2"),
                NewCitation("adams", day, "CT-3"),
                NewCitation("Baker", day, "CT-4"));
            await write.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var sorted = await read.Citations.AsNoTracking()
            .OrderBy(c => c.Description)
            .Select(c => c.Description)
            .ToListAsync();

        // SQLite would give Adams, Baker, adams, baker.
        Assert.Equal(new[] { "adams", "Adams", "baker", "Baker" }, sorted);
    }

    [PostgresFact]
    public async Task TextComparison_IsCaseSensitive_UnlessTheQueryLowerCasesBothSides()
    {
        await using (var write = Database.CreateAppContext())
        {
            write.Citations.Add(NewCitation("Speeding in a School Zone", new DateTime(2026, 1, 1), "CT-1"));
            await write.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var term = "school";

        Assert.False(await read.Citations.AnyAsync(c => EF.Functions.Like(c.Description, "%" + term + "%")));
        Assert.False(await read.Citations.AnyAsync(c => c.Description.Contains(term)));
        Assert.True(await read.Citations.AnyAsync(c => c.Description.ToLower().Contains(term.ToLower())));
    }

    [PostgresFact]
    public async Task TheAccountsSchema_Builds_AndSavesAJurisdictionAnAgencyAndAUser()
    {
        using var accounts = new PostgresTestDatabase();
        await using (var write = accounts.CreateAuthContext())
        {
            await write.Database.EnsureCreatedAsync();

            var jurisdiction = Jurisdiction.Create("Demo County", "TX", "DEMO");
            var agency = Agency.Create(jurisdiction.Id, "Demo Police Department", "DPD");
            var user = new ApplicationUser
            {
                UserName = "officer@example.test",
                NormalizedUserName = "OFFICER@EXAMPLE.TEST",
                Email = "officer@example.test",
                NormalizedEmail = "OFFICER@EXAMPLE.TEST",
                FirstName = "Test",
                LastName = "Officer",
                IsActive = true,
                JurisdictionId = jurisdiction.Id,
                AgencyId = agency.Id,
                LockoutEnd = DateTimeOffset.UtcNow.AddYears(100),
            };

            write.Jurisdictions.Add(jurisdiction);
            write.Agencies.Add(agency);
            write.Users.Add(user);
            write.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agency.Id));
            write.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "demo", ClaimValue = "1" });
            await write.SaveChangesAsync();
        }

        await using var read = accounts.CreateAuthContext();
        var stored = await read.Users.AsNoTracking().SingleAsync();

        Assert.Equal("officer@example.test", stored.Email);
        Assert.Equal(TimeSpan.Zero, stored.LockoutEnd!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, (await read.Agencies.AsNoTracking().SingleAsync()).CreatedAtUtc.Offset);
        Assert.Equal(1, await read.UserClaims.CountAsync());
        // AuthDbContext keeps its tables in their own schema.
        Assert.Equal("auth", accounts.Query("SELECT DISTINCT schemaname FROM pg_tables WHERE tablename = 'Agencies'").Single());
    }
}
