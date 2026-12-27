using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.WorkNotices;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The statements behind the notifications (roadmap 4.4) on a real PostgreSQL built by the migrations: the oldest beyond a hundred goes,
/// a second delivery finds its row by the time PostgreSQL kept, and two events about one thing told at once are one row that says the later.
/// </summary>
public sealed class PostgresWorkNoticeTests : IDisposable
{
    /// <summary>With more digits than PostgreSQL keeps, as a clock gives them.</summary>
    private static readonly DateTime Now = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);

    private readonly PostgresTestDatabase? _database;
    private readonly Guid _officer = Guid.NewGuid();
    private readonly Guid _supervisor = Guid.NewGuid();
    private Guid _incident;

    public PostgresWorkNoticeTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = _database.TenantId,
                AgencyId = _database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            app.Incidents.Add(incident);
            app.SaveChanges();
            _incident = incident.Id;
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    private IncidentReopenRequestDeclinedDomainEvent Declined(DateTime at) =>
        new(_incident, Guid.NewGuid(), _supervisor, _officer) { OccurredOnUtc = at };

    private IncidentReopenRequestApprovedDomainEvent Approved(DateTime at) =>
        new(_incident, Guid.NewGuid(), _supervisor, _officer, ReopenedDirectly: false) { OccurredOnUtc = at };

    [PostgresFact]
    public async Task The_oldest_beyond_a_hundred_goes_and_nobody_elses()
    {
        WorkNotice Row(int hoursAgo, Guid? user = null) => new(
            Database.TenantId, Database.AgencyId, user ?? _officer, WorkNoticeKinds.Approved, PinnedRecordTypes.Incident, _incident, Guid.NewGuid(),
            _supervisor, Now.AddHours(-hoursAgo));
        var mine = Enumerable.Range(1, WorkNotice.MaxPerUser).Select(hours => Row(hours)).ToList();
        var colleagues = Row(500, Guid.NewGuid());
        await using (var context = Database.CreateAppContext())
        {
            context.WorkNotices.AddRange([.. mine, colleagues]);
            await context.SaveChangesAsync();
        }

        await using (var context = Database.CreateAppContext())
            await new WorkNoticeHandler(context).Handle(Declined(Now), default);

        await using var after = Database.CreateAppContext();
        var left = await after.WorkNotices.IgnoreQueryFilters().Select(n => new { n.Id, n.Kind }).ToListAsync();
        Assert.Equal(mine[..^1].Select(n => n.Id).Append(colleagues.Id).Order(), left.Where(n => n.Kind == WorkNoticeKinds.Approved).Select(n => n.Id).Order());
        Assert.Single(left, n => n.Kind == WorkNoticeKinds.ReopenDeclined);
    }

    [PostgresFact]
    public async Task A_second_delivery_brings_no_cleared_notice_back()
    {
        await using (var context = Database.CreateAppContext())
            await new WorkNoticeHandler(context).Handle(Declined(Now), default);
        await using (var context = Database.CreateAppContext())
            await context.WorkNotices.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(n => n.ClearedAtUtc, Now.AddMinutes(1)));

        await using (var context = Database.CreateAppContext())
            await new WorkNoticeHandler(context).Handle(Declined(Now), default);

        await using var after = Database.CreateAppContext();
        Assert.NotNull((await after.WorkNotices.IgnoreQueryFilters().SingleAsync()).ClearedAtUtc);
    }

    [PostgresFact]
    public Task Two_events_told_at_once_are_one_row_that_says_the_later() => ToldAtOnceAsync(otherMinutesLater: 1, WorkNoticeKinds.ReopenApproved);

    [PostgresFact]
    public Task An_earlier_event_told_first_gives_way() => ToldAtOnceAsync(otherMinutesLater: -1, WorkNoticeKinds.ReopenDeclined);

    private async Task ToldAtOnceAsync(int otherMinutesLater, string says)
    {
        var other = new BeforeSave(async () =>
        {
            await using var context = Database.CreateAppContext();
            await new WorkNoticeHandler(context).Handle(Approved(Now.AddMinutes(otherMinutesLater)), default);
        });
        await using (var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(other).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher()))
            await new WorkNoticeHandler(context).Handle(Declined(Now), default);

        Assert.True(other.Ran);
        await using var after = Database.CreateAppContext();
        Assert.Equal(says, (await after.WorkNotices.IgnoreQueryFilters().SingleAsync()).Kind);
    }

    /// <summary>Tells another event between this one's read and its write.</summary>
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
}
