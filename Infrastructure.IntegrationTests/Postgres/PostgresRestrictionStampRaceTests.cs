using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, PR 3 (the restriction ledger), on PostgreSQL: two saves that change one record's restrictions at once, each
/// on a connection of its own, are stamped one after the other under the stamper's advisory lock, so the second reads what
/// the first committed. Without the lock both would read the ledger before either committed and the one that wrote last
/// would drop the other's category. (The in-memory SQLite tests write one transaction at a time and cannot show this.)
/// </summary>
public sealed class PostgresRestrictionStampRaceTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresRestrictionStampRaceTests()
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

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    private async Task<Guid> IncidentAsync(string number)
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Race", CFSNum = "" },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        return incident.Id;
    }

    private async Task ApplyAsync(Guid incidentId, RecordRestrictions category, Barrier together)
    {
        await using var app = Database.CreateAppContext();
        app.Set<RecordRestriction>().Add(RecordRestriction.Apply(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident,
            incidentId, category, "At the same moment.", Guid.NewGuid(), DateTime.UtcNow));
        together.SignalAndWait();
        await app.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Two_saves_restricting_one_record_at_once_each_keep_their_category_on_postgres()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 25; i++)
            ids.Add(await IncidentAsync($"26-RS{i:D4}"));

        foreach (var id in ids)
        {
            using var together = new Barrier(2);
            await Task.WhenAll(
                Task.Run(() => ApplyAsync(id, RecordRestrictions.Sensitive, together)),
                Task.Run(() => ApplyAsync(id, RecordRestrictions.Internal, together)));
        }

        await using var check = Database.CreateAppContext();
        foreach (var id in ids)
            Assert.Equal(RecordRestrictions.Sensitive | RecordRestrictions.Internal,
                (await check.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == id)).Flags);
    }
}
