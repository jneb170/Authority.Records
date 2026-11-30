using Infrastructure.IntegrationTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Home;

/// <summary>
/// How a save keeps the per-user store of recent changes (<see cref="UserRecordChange"/>, roadmap 2.2) when it fails,
/// when it changes more records than the store keeps, and when the same user's other save prunes the row it moves
/// forward. On in-memory SQLite, with each context signed in as the user named.
/// </summary>
public sealed class UserRecordChangeSaveTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _colleague = Guid.NewGuid();
    private int _incidents;

    public UserRecordChangeSaveTests()
    {
        _connection.Open();
        using var db = Create(Guid.Empty);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task A_save_moving_its_row_forward_succeeds_when_the_users_other_save_prunes_that_row_meanwhile()
    {
        var incidentId = (await AddIncidentsAsync(1))[0];
        await AddRowsAsync((incidentId, DateTime.UtcNow.AddHours(-1)));

        await using (var save = Create(_me, new DeleteTheUsersRowsWhileSaving(_me)))
        {
            var incident = await save.Incidents.SingleAsync(i => i.Id == incidentId);
            save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await save.SaveChangesAsync();
        }

        await using var check = Create(Guid.Empty);
        Assert.Equal(RecordStatus.Open, (await check.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incidentId)).Status);
    }

    [Fact]
    public async Task A_save_that_fails_leaves_the_users_rows_as_they_were()
    {
        // The user is at the limit; one record they changed before (an old row) and one they never changed.
        var ids = await AddIncidentsAsync(2);
        var (changedBefore, neverChanged) = (ids[0], ids[1]);
        var noted = DateTime.UtcNow.AddHours(-1);
        var others = await AddRowsAsync(Enumerable.Range(1, UserRecordChange.KeptPerUser - 1)
            .Select(i => (Guid.NewGuid(), noted.AddMinutes(-i))).Prepend((changedBefore, noted)).ToArray());

        await using var mine = Create(_me);
        var stale = await mine.Incidents.SingleAsync(i => i.Id == neverChanged);
        var other = await mine.Incidents.SingleAsync(i => i.Id == changedBefore);
        // A colleague saves the same report first: the user's save of it is refused as a conflict.
        await using (var theirs = Create(_colleague))
        {
            var incident = await theirs.Incidents.SingleAsync(i => i.Id == neverChanged);
            theirs.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Closed;
            await theirs.SaveChangesAsync();
        }
        mine.Entry(stale).Property(i => i.Status).CurrentValue = RecordStatus.Open;
        mine.Entry(other).Property(i => i.Status).CurrentValue = RecordStatus.Open;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => mine.SaveChangesAsync());

        // Nothing moved forward, nothing pruned, nothing added.
        Assert.Equal(others, await RowsAsync());

        // Saved again after a reload, as the page does: one row for each record, the old one moved forward.
        await using (var reloaded = Create(_me))
        {
            foreach (var incident in await reloaded.Incidents.Where(i => i.Id == neverChanged || i.Id == changedBefore).ToListAsync())
                reloaded.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Archived;
            await reloaded.SaveChangesAsync();
        }

        var after = await RowsAsync();
        Assert.Equal(UserRecordChange.KeptPerUser, after.Count);
        Assert.True(after[changedBefore] > noted);
        Assert.Contains(neverChanged, after.Keys);
        // The oldest row made room for the new one.
        Assert.DoesNotContain(others.OrderBy(r => r.Value).First().Key, after.Keys);
    }

    [Fact]
    public async Task A_save_of_more_records_than_the_limit_keeps_them_all_until_the_next_save_that_adds_a_row()
    {
        var older = await AddRowsAsync(Enumerable.Range(1, 3).Select(i => (Guid.NewGuid(), DateTime.UtcNow.AddDays(-i))).ToArray());
        var many = await AddIncidentsAsync(UserRecordChange.KeptPerUser + 1);
        var next = (await AddIncidentsAsync(1))[0];

        await using (var save = Create(_me))
        {
            foreach (var incident in await save.Incidents.Where(i => many.Contains(i.Id)).ToListAsync())
                save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await save.SaveChangesAsync();
        }
        var rows = await RowsAsync();
        Assert.Equal(many.Order(), rows.Keys.Order());
        Assert.Empty(older.Keys.Intersect(rows.Keys));

        await using (var save = Create(_me))
        {
            var incident = await save.Incidents.SingleAsync(i => i.Id == next);
            save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await save.SaveChangesAsync();
        }
        rows = await RowsAsync();
        Assert.Equal(UserRecordChange.KeptPerUser, rows.Count);
        Assert.Contains(next, rows.Keys);
    }

    private async Task<List<Guid>> AddIncidentsAsync(int count)
    {
        await using var db = Create(Guid.Empty);
        var incidents = Enumerable.Range(0, count).Select(_ => new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = $"26-{++_incidents:D6}", LocalNum = "", Description = "Test", CFSNum = "" },
        })).ToList();
        db.Incidents.AddRange(incidents);
        await db.SaveChangesAsync();
        return incidents.Select(i => i.Id).ToList();
    }

    /// <summary>Stores rows for the user as earlier changes left them; returns every row of the user's, by record.</summary>
    private async Task<Dictionary<Guid, DateTime>> AddRowsAsync(params (Guid RecordId, DateTime AtUtc)[] rows)
    {
        await using (var db = Create(Guid.Empty))
        {
            db.Set<UserRecordChange>().AddRange(rows.Select(r =>
                new UserRecordChange(_jurisdictionId, _agencyId, _me, UserRecordChangeTypes.Incident, r.RecordId, r.AtUtc)));
            await db.SaveChangesAsync();
        }
        return await RowsAsync();
    }

    private async Task<Dictionary<Guid, DateTime>> RowsAsync()
    {
        await using var db = Create(Guid.Empty);
        return await db.Set<UserRecordChange>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.UserId == _me)
            .ToDictionaryAsync(c => c.RecordId, c => c.LastChangedAtUtc);
    }

    private AppDbContext Create(Guid userId, params IInterceptor[] interceptors) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options,
            new SignedIn(_jurisdictionId, _agencyId, userId),
            new TestDomainEventDispatcher());

    /// <summary>The user's other save pruning their rows after this save noted its change and before it writes.</summary>
    private sealed class DeleteTheUsersRowsWhileSaving(Guid userId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await eventData.Context!.Set<UserRecordChange>().IgnoreQueryFilters()
                .Where(c => c.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);
            return result;
        }
    }

    private sealed class SignedIn(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) { }
    }
}
