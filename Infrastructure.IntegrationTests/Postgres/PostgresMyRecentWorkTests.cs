using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The home page's own work (<see cref="GetMyRecentWorkQuery"/>) on PostgreSQL, which the API tests run on SQLite: the
/// returned reports' review subquery (over no returned report, so the read of their rows is skipped), the drafts, the
/// ordering by the user's own last action and the recent list joined to the per-user store of changes are translated and
/// run, and answer only the user's records; and a save prunes that store with its set-based delete.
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
        // A colleague's report, opened, that the user changed: a recent record, not a draft.
        var changed = await AddIncidentAsync("26-000003", colleague, changedBy: me);
        await using (var store = Database.CreateAppContext())
        {
            store.Set<UserRecordChange>().Add(new UserRecordChange(
                Database.TenantId, Database.AgencyId, me, UserRecordChangeTypes.Incident, changed, DateTime.UtcNow.AddMinutes(-5)));
            await store.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var work = await new GetMyRecentWorkHandler(read, new TestTenantProvider(Database.TenantId, Database.AgencyId), new User(me), new Modules.Records.Application.Common.Behaviors.NullCurrentUserContext())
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

    [PostgresFact]
    public async Task AChangeOfMine_IsKeptAfterAColleaguesLaterChange_AndTheStoreIsPruned_OnPostgres()
    {
        var me = Guid.NewGuid();
        var colleague = Guid.NewGuid();
        // A colleague's report the user changed, then the colleague changed after them: its stamps no longer say so.
        var theirs = await AddIncidentAsync("26-000011", colleague, changedBy: colleague);
        var now = DateTime.UtcNow;
        var seeded = Enumerable.Range(1, UserRecordChange.KeptPerUser)
            .Select(i => new UserRecordChange(Database.TenantId, Database.AgencyId, me, UserRecordChangeTypes.Name, Guid.NewGuid(), now.AddHours(-1).AddMinutes(-i)))
            .ToList();
        await using (var seed = Database.CreateAppContext())
        {
            seed.Set<UserRecordChange>().AddRange(seeded);
            await seed.SaveChangesAsync();
        }

        // The user's save of the report notes it and prunes the oldest row: the set-based delete runs on PostgreSQL.
        await using (var save = CreateAppContextAs(me))
        {
            var incident = await save.Incidents.SingleAsync(i => i.Id == theirs);
            save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Closed;
            await save.SaveChangesAsync();
        }
        await using (var check = Database.CreateAppContext())
        {
            var rows = await check.Set<UserRecordChange>().IgnoreQueryFilters().Where(r => r.UserId == me).ToListAsync();
            Assert.Equal(UserRecordChange.KeptPerUser, rows.Count);
            Assert.Contains(rows, r => r.RecordId == theirs && r.RecordType == UserRecordChangeTypes.Incident);
            Assert.DoesNotContain(rows, r => r.Id == seeded[^1].Id);
        }

        // A second save moves the row forward with its set-based update, in place.
        DateTime firstNoted;
        await using (var check = Database.CreateAppContext())
            firstNoted = (await check.Set<UserRecordChange>().IgnoreQueryFilters().SingleAsync(r => r.UserId == me && r.RecordId == theirs)).LastChangedAtUtc;
        await using (var save = CreateAppContextAs(me))
        {
            var incident = await save.Incidents.SingleAsync(i => i.Id == theirs);
            save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await save.SaveChangesAsync();
        }
        await using (var check = Database.CreateAppContext())
        {
            var row = await check.Set<UserRecordChange>().IgnoreQueryFilters().SingleAsync(r => r.UserId == me && r.RecordId == theirs);
            Assert.True(row.LastChangedAtUtc > firstNoted);
            Assert.Equal(UserRecordChange.KeptPerUser, await check.Set<UserRecordChange>().IgnoreQueryFilters().CountAsync(r => r.UserId == me));
        }

        await using var read = Database.CreateAppContext();
        var work = await new GetMyRecentWorkHandler(read, new TestTenantProvider(Database.TenantId, Database.AgencyId), new User(me), new Modules.Records.Application.Common.Behaviors.NullCurrentUserContext())
            .Handle(new GetMyRecentWorkQuery(), CancellationToken.None);

        var recent = Assert.Single(work.Recent);
        Assert.Equal(theirs, recent.RecordId);
        Assert.Equal("Changed", recent.Activity);
        Assert.Empty(work.Drafts);
    }

    /// <summary>A context whose saves are the user's, in the test agency, as a signed-in request's are.</summary>
    private AppDbContext CreateAppContextAs(Guid userId) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            new SignedIn(Database.TenantId, Database.AgencyId, userId),
            new TestDomainEventDispatcher());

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

    private sealed class SignedIn(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class User(Guid userId) : IModificationContext
    {
        public Guid UserId => userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
