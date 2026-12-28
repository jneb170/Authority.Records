using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1G.0 PR 1 on PostgreSQL, which production runs and the pipeline tests do not: two changes to one interface
/// connection saved at once. Both passed the version check, and the second's history row takes the connection version the
/// first's took; the unique history index answers, and the context turns it into a conflict to read again and retry
/// (<c>AppDbContext.IsInterfaceHistoryRace</c>), as the API's 409.
/// </summary>
public sealed class PostgresInterfaceConnectionTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly PostgresTestDatabase? _database;

    public PostgresInterfaceConnectionTests()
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
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task Two_changes_to_one_connection_at_once_are_a_conflict_on_postgres()
    {
        Guid id;
        await using (var app = Database.CreateAppContext())
        {
            var made = InterfaceConnection.Create(Database.TenantId, Database.AgencyId, "loopback", "Bench", Admin, At);
            app.InterfaceConnections.Add(made);
            await app.SaveChangesAsync();
            id = made.Id;
        }

        await using (var first = Database.CreateAppContext())
        await using (var second = Database.CreateAppContext())
        {
            var a = await first.InterfaceConnections.SingleAsync(c => c.Id == id);
            var b = await second.InterfaceConnections.SingleAsync(c => c.Id == id);
            a.Rename("First", Admin, At);
            await first.SaveChangesAsync();

            b.Rename("Second", Admin, At);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        }

        await using var read = Database.CreateAppContext();
        Assert.Equal("First", (await read.InterfaceConnections.SingleAsync(c => c.Id == id)).Name);
        Assert.Equal([1L, 2L], await read.InterfaceConnectionChanges
            .Where(c => c.ConnectionId == id).OrderBy(c => c.ConnectionVersion).Select(c => c.ConnectionVersion).ToListAsync());
    }
}
