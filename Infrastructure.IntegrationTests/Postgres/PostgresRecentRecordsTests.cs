using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The recent list's statements (roadmap 5.1) on a real PostgreSQL built by the migrations: the oldest beyond the limit goes, and a
/// record opened in two tabs at once is one row, the second save having met the unique index.
/// </summary>
public sealed class PostgresRecentRecordsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private readonly PostgresTestDatabase? _database;
    private readonly Guid _me = Guid.NewGuid();
    private Guid _car;

    public PostgresRecentRecordsTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
            var car = new Vehicle(_database.TenantId, _database.AgencyId, new VehicleDetails { ModelYear = 2019, Model = "F-150", VehicleTypeCode = VehicleTypes.Automobile }, DateTime.UtcNow.Date);
            app.Vehicles.Add(car);
            app.SaveChanges();
            _car = car.Id;
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    [PostgresFact]
    public async Task The_oldest_of_the_type_beyond_the_limit_goes_and_nothing_else()
    {
        RecentRecord Row(string type, int minutesAgo, Guid? user = null) => new(
            Database.TenantId, Database.AgencyId, user ?? _me, type, Guid.NewGuid(), RecentRecordAct.Opened, Now.AddMinutes(-minutesAgo));
        var cars = Enumerable.Range(1, RecentRecord.MaxPerType).Select(minutes => Row(PinnedRecordTypes.Vehicle, minutes)).ToList();
        var place = Row(PinnedRecordTypes.Location, 500);
        var colleagues = Row(PinnedRecordTypes.Vehicle, 500, Guid.NewGuid());
        await using (var context = Database.CreateAppContext())
        {
            context.RecentRecords.AddRange([.. cars, place, colleagues]);
            await context.SaveChangesAsync();
        }

        await using (var context = Database.CreateAppContext())
            await OpenAsync(context, RecentRecordAct.Opened);

        await using var after = Database.CreateAppContext();
        var left = await after.RecentRecords.IgnoreQueryFilters().Select(r => r.RecordId).ToListAsync();
        Assert.Equal([.. cars[..^1].Select(r => r.RecordId).Append(_car).Append(place.RecordId).Append(colleagues.RecordId).Order()], left.Order());
    }

    [PostgresFact]
    public async Task A_record_opened_in_two_tabs_at_once_is_one_row()
    {
        var otherTab = new BeforeSave(async () =>
        {
            await using var context = Database.CreateAppContext();
            await OpenAsync(context, RecentRecordAct.Opened);
        });
        await using (var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(otherTab).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher()))
            await OpenAsync(context, RecentRecordAct.Used);

        Assert.True(otherTab.Ran);
        await using var after = Database.CreateAppContext();
        var row = await after.RecentRecords.IgnoreQueryFilters().SingleAsync();
        Assert.Equal((_car, Now, Now), (row.RecordId, row.LastOpenedAtUtc, row.LastUsedAtUtc));
    }

    private Task OpenAsync(AppDbContext context, RecentRecordAct act) =>
        new NoteRecentRecordHandler(context, new MyTenant(Database.TenantId, Database.AgencyId, _me), new TestCurrentUser(), new StoppedClock())
            .Handle(new NoteRecentRecordCommand(PinnedRecordTypes.Vehicle, _car, act), default);

    /// <summary>Runs another request's whole save between this one's read and its write.</summary>
    private sealed class BeforeSave(Func<Task> other) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await other();
            }
            return result;
        }
    }

    private sealed class StoppedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class MyTenant(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) { }
    }
}
