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
/// A user's two saves at once (two tabs): one save's prune of the per-user store (<see cref="UserRecordChange"/>) may
/// delete the very row the other save is moving forward. The save must still succeed, not fail as a concurrency conflict
/// with nobody else involved. Simulated on in-memory SQLite by deleting the user's rows while the save writes.
/// </summary>
public sealed class UserRecordChangePruneRaceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();

    public UserRecordChangePruneRaceTests()
    {
        _connection.Open();
        using var db = Create(Guid.Empty);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task A_save_moving_its_row_forward_succeeds_when_the_users_other_save_prunes_that_row_meanwhile()
    {
        Guid incidentId;
        await using (var seed = Create(Guid.Empty))
        {
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = _jurisdictionId,
                AgencyId = _agencyId,
                Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            seed.Incidents.Add(incident);
            seed.Set<UserRecordChange>().Add(new UserRecordChange(
                _jurisdictionId, _agencyId, _me, UserRecordChangeTypes.Incident, incident.Id, DateTime.UtcNow.AddHours(-1)));
            await seed.SaveChangesAsync();
            incidentId = incident.Id;
        }

        await using (var save = Create(_me, new DeleteTheUsersRowsWhileSaving(_me)))
        {
            var incident = await save.Incidents.SingleAsync(i => i.Id == incidentId);
            save.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await save.SaveChangesAsync();
        }

        await using var check = Create(Guid.Empty);
        Assert.Equal(RecordStatus.Open, (await check.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incidentId)).Status);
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
