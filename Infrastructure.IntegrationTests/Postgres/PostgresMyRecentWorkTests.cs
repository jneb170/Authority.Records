using Infrastructure.IntegrationTests.Common;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The home page's own work (<see cref="GetMyRecentWorkQuery"/>) on PostgreSQL, which the API tests run on SQLite: the
/// returned reports' review subquery (over no returned report, so the read of their rows is skipped), the drafts, the
/// ordering by the user's own last action and the recent list are translated and run, and answer only the user's records.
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
        // A colleague's report, opened, whose last change was the user's: a recent record, not a draft.
        var changed = await AddIncidentAsync("26-000003", colleague, changedBy: me);

        await using var read = Database.CreateAppContext();
        var work = await new GetMyRecentWorkHandler(read, new TestTenantProvider(Database.TenantId, Database.AgencyId), new User(me))
            .Handle(new GetMyRecentWorkQuery(), CancellationToken.None);

        var draft = Assert.Single(work.Drafts);
        Assert.Equal(mine, draft.RecordId);
        Assert.Equal("Draft", draft.Status);
        Assert.Equal(1, work.DraftCount);
        var recent = Assert.Single(work.Recent);
        Assert.Equal(changed, recent.RecordId);
        Assert.Equal("Changed", recent.Activity);
        Assert.Equal("Open", recent.Status);
        Assert.DoesNotContain(theirs, work.Drafts.Concat(work.Recent).Select(i => i.RecordId));
    }

    private async Task<Guid> AddIncidentAsync(string number, Guid createdBy, Guid? changedBy = null)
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
        var created = DateTime.UtcNow.AddMinutes(-10);
        app.Entry(incident).Property(i => i.CreatedAt).CurrentValue = created;
        if (changedBy is { } editor)
        {
            app.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            app.Entry(incident).Property(i => i.ModifiedBy).CurrentValue = editor;
            app.Entry(incident).Property(i => i.ModifiedAt).CurrentValue = created.AddMinutes(5);
        }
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
