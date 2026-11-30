using Infrastructure.IntegrationTests.Common;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The home page's own work (<see cref="GetMyRecentWorkQuery"/>) on PostgreSQL, which the API tests run on SQLite: its
/// reads (the returned reports' review subquery, the "my last action" ordering, the drafts left out of the recent list)
/// are translated and answer only the user's own records.
/// </summary>
public sealed class PostgresMyRecentWorkTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresMyRecentWorkTests()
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
    public async Task TheUsersOwnWork_IsReadOnPostgres_AndNobodyElsesIs()
    {
        var me = Guid.NewGuid();
        var colleague = Guid.NewGuid();
        var mine = await AddIncidentAsync("26-000001", me);
        var theirs = await AddIncidentAsync("26-000002", colleague);

        await using var read = Database.CreateAppContext();
        var work = await new GetMyRecentWorkHandler(read, new TestTenantProvider(Database.TenantId, Database.AgencyId), new User(me))
            .Handle(new GetMyRecentWorkQuery(), CancellationToken.None);

        var draft = Assert.Single(work.Drafts);
        Assert.Equal(mine, draft.RecordId);
        Assert.Equal("Draft", draft.Status);
        Assert.Equal(1, work.DraftCount);
        Assert.Empty(work.Recent);
        Assert.DoesNotContain(theirs, work.Drafts.Concat(work.Recent).Select(i => i.RecordId));
    }

    private async Task<Guid> AddIncidentAsync(string number, Guid createdBy)
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Test", CFSNum = "" },
        });
        app.Incidents.Add(incident);
        // The interceptor that stamps the user is not on a hand-built context; the stamp is what the query reads.
        app.Entry(incident).Property(i => i.CreatedBy).CurrentValue = createdBy;
        app.Entry(incident).Property(i => i.CreatedAt).CurrentValue = DateTime.UtcNow;
        await app.SaveChangesAsync();
        app.IncidentReadModels.Add(IncidentReadModel.From(incident, 0, 0));
        await app.SaveChangesAsync();
        return incident.Id;
    }

    private sealed class User(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
