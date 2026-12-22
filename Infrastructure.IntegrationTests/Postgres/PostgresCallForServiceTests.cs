using System.Text;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Calls for service on PostgreSQL (roadmap 1G.0 PR 5a), which production runs and the pipeline tests do not: a file's calls
/// stored by two workers at once, two first messages of one call at once ending as one call, who sees a call (D11), the
/// list and the numbering check as PostgreSQL runs them, and an old call's deletion while a report is started from it.
/// </summary>
public sealed class PostgresCallForServiceTests : IDisposable
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    private static readonly InterfaceMappingLine[] Lines =
    [
        new(CallForServiceMessage.CallNumber, new InterfaceCopyChange("no")),
        new(CallForServiceMessage.UpdateSequence, new InterfaceCopyChange("seq")),
        new(CallForServiceMessage.ReceivedAt, new InterfaceDateTimeChange("received", InterfaceDatePattern.Iso8601, null)),
        new(CallForServiceMessage.TypeReceived, new InterfaceCopyChange("type")),
        new(CallForServiceMessage.TypeReceivedCode, new InterfaceCrosswalkChange("type")),
        new(CallForServiceMessage.Address, new InterfaceCopyChange("address")),
        new(CallForServiceMessage.Remarks, new InterfaceCopyChange("remarks")),
    ];

    private readonly PostgresTestDatabase? _database;
    private readonly TestFieldKeys _keys = new();
    private readonly MovableClock _time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider? _services;

    public PostgresCallForServiceTests()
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

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddTransient(_ => _database.CreateAppContext());
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_database.TenantId, _database.AgencyId));
        services.AddInterfaceConnectors();
        services.AddSingleton(_keys.Protector);
        services.AddSingleton<IUserDirectory>(new EmptyUserDirectory());
        _services = services.BuildServiceProvider();
    }

    private PostgresTestDatabase Database => _database!;

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public void Dispose()
    {
        _services?.Dispose();
        _keys.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Two_workers_at_once_store_each_call_once_whichever_message_of_it_comes_first_on_postgres()
    {
        var connection = await DispatchAsync();
        // Three messages of each of ten calls, all waiting: whichever is applied first makes the call, and the newest stands.
        await ReceiveAsync(connection, Enumerable.Range(1, 10).SelectMany(call => new[] { 2, 3, 1 }.Select(sequence =>
            $"{{\"no\":\"26-{call:D4}\",\"seq\":\"{sequence}\",\"received\":\"2026-12-20T14:05\",\"type\":\"THEFT\",\"address\":\"{sequence} Oak St\",\"remarks\":\"r{sequence}\"}}")));

        // A worker that lost a race waits before it tries again, so passes go on until nothing waits.
        for (var pass = 0; pass < 12 && await WaitingAsync() > 0; pass++)
        {
            await Task.WhenAll(Worker().RunOnceAsync(CancellationToken.None), Worker().RunOnceAsync(CancellationToken.None)).WaitAsync(TimeSpan.FromMinutes(2));
            _time.Advance(InterfaceMessage.LongestWait);
        }

        await using var db = Database.CreateAppContext();
        var calls = await db.CallsForService.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal(10, calls.Count);
        Assert.All(calls, c => Assert.Equal((1, 3, "3 Oak St", true), (c.SourceKeyUse, c.UpdateSequence, c.Address, c.HasRemarks)));
        Assert.Equal(10, await db.CallRemarks.CountAsync());
        // Every message ended, and names its call.
        Assert.Equal(30, await db.InterfaceMessageRecords.CountAsync());
        Assert.False(await db.InterfaceMessages.IgnoreQueryFilters()
            .AnyAsync(m => m.Outcome != InterfaceMessageOutcome.Stored && m.Outcome != InterfaceMessageOutcome.Superseded));
    }

    [PostgresFact]
    public async Task Who_sees_a_call_the_list_and_the_numbering_check_run_on_postgres()
    {
        var connection = await DispatchAsync();
        await ReceiveAsync(connection, new[] { ("26-0001", "THEFT"), ("26-0002", "RUNAWAY"), ("26-0003", "THEFT"), ("26-0004", "THEFT"), ("26-0007", "THEFT") }
            .Select(c => $"{{\"no\":\"{c.Item1}\",\"received\":\"2026-12-20T14:05\",\"type\":\"{c.Item2}\",\"address\":\"1 ELM St\"}}"));
        await Worker().RunOnceAsync(CancellationToken.None);
        var open = await LinkAsync("26-0003", RecordRestrictions.None);
        var restricted = await LinkAsync("26-0004", RecordRestrictions.Sensitive);

        Func<string, bool> officer = p => p is Permissions.CallRead or Permissions.IncidentRead;
        Assert.Equal(["26-0001", "26-0003", "26-0007"], await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, officer)));
        Assert.Equal(["26-0001", "26-0002", "26-0003", "26-0007"],
            await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, p => officer(p) || p == Permissions.RestrictedJuvenile)));
        Assert.Equal(["26-0001", "26-0007"], await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, p => p == Permissions.CallRead)));
        Assert.Empty(await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, p => p == Permissions.IncidentRead)));
        await using (var db = Database.CreateAppContext())
        {
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, restricted, Officer,
                RecordAccessReason.Contributor, Now));
            await db.SaveChangesAsync();
        }
        Assert.Equal(["26-0001", "26-0003", "26-0004", "26-0007"], await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, officer)));
        Assert.Equal(["26-0003"], await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, officer), new GetCallsPageQuery(IncidentId: open)));

        // Every filter at once, the search ignoring case, on the days of the agency's calendar.
        Assert.Equal(["26-0001", "26-0007"], await ListedAsync(RecordAccess.For(Database.AgencyId, Officer, officer), new GetCallsPageQuery(
            "elm", new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 20), ReportNeed: CallReportNeed.NotSaid, HasReport: false, SortField: CallSortFields.CallNumber)));

        await using var context = Database.CreateAppContext();
        var breaks = await new GetCallNumberingBreaksHandler(context, new TestTenantProvider(Database.TenantId, Database.AgencyId))
            .Handle(new GetCallNumberingBreaksQuery(connection.Id, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 20)), CancellationToken.None);
        Assert.Equal([new CallNumberingBreakDto("26-0005", "26-0006", 2)], breaks.Breaks);
    }

    [PostgresFact]
    public async Task An_old_call_goes_with_its_remarks_and_one_a_report_is_being_started_from_stays_on_postgres()
    {
        var connection = await DispatchAsync();
        await ReceiveAsync(connection, new[] { "26-0001", "26-0002" }
            .Select(no => $"{{\"no\":\"{no}\",\"received\":\"2026-12-20T14:05\",\"type\":\"THEFT\",\"remarks\":\"r\"}}"));
        await Worker().RunOnceAsync(CancellationToken.None);
        await using (var db = Database.CreateAppContext())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(Database.TenantId, Database.AgencyId, ConfigurationKeys.InterfaceCallDays, "800"));
            await db.SaveChangesAsync();
        }
        _time.Advance(TimeSpan.FromDays(801));

        // The report's save has written its link and not yet committed when the cleaner comes to the call: the cleaner waits for
        // it, finds the call has a report, and leaves this pass undone.
        await using (var starting = Database.CreateAppContext())
        {
            await using var transaction = await starting.Database.BeginTransactionAsync();
            await StartReportAsync(starting, "26-0002");
            var cleaning = Task.Run(() => Cleaner().RunOnceAsync(CancellationToken.None));
            await UntilTheCleanerWaitsAsync(cleaning);
            await transaction.CommitAsync();
            await cleaning.WaitAsync(TimeSpan.FromMinutes(2));
        }
        Assert.Equal((2, 2, 0), await HeldAsync());

        await Cleaner().RunOnceAsync(CancellationToken.None);
        Assert.Equal((1, 1, 1), await HeldAsync());
        await using var after = Database.CreateAppContext();
        Assert.Equal("26-0002", (await after.CallsForService.IgnoreQueryFilters().SingleAsync()).CallNumber);
    }

    [PostgresFact]
    public async Task A_call_deleted_while_a_report_is_started_from_it_is_not_found_and_leaves_no_report_on_postgres()
    {
        await ReceiveAsync(await DispatchAsync(), ["{\"no\":\"26-0001\",\"received\":\"2026-12-20T14:05\",\"type\":\"THEFT\"}"]);
        await Worker().RunOnceAsync(CancellationToken.None);
        Guid callId;
        await using (var db = Database.CreateAppContext())
            callId = (await db.CallsForService.SingleAsync()).Id;

        // The cleaner gets there first, as the report itself is about to be saved.
        var tenant = new OfficerTenant(Database.TenantId, Database.AgencyId);
        await using var starting = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(new BeforeTheIncident(async () =>
            {
                await using var other = Database.CreateAppContext();
                Assert.Equal(1, await other.CallsForService.Where(c => c.Id == callId).ExecuteDeleteAsync());
            })).Options,
            tenant,
            new TestDomainEventDispatcher());
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => new CreateIncidentHandler(starting, tenant, new IncidentFactory(), time: _time)
            .Handle(new CreateIncidentCommand(new IncidentDetails { IncidentNum = "I-1", LocalNum = string.Empty }, FromCallId: callId), CancellationToken.None));

        Assert.Equal(CreateIncidentHandler.CallNotFound, refusal.Message);
        await using var after = Database.CreateAppContext();
        Assert.Equal((0, 0), (await after.CallsForService.CountAsync(), await after.Incidents.IgnoreQueryFilters().CountAsync()));
    }

    /// <summary>The officer, signed in to the agency.</summary>
    private sealed class OfficerTenant(Guid jurisdictionId, Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Officer;
        public void SetJurisdictionId(Guid value) => throw new NotSupportedException();
    }

    /// <summary>Runs <paramref name="act"/> as the save that adds the incident starts.</summary>
    private sealed class BeforeTheIncident(Func<Task> act) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Incident>().Any(e => e.State == EntityState.Added))
                await act();
            return result;
        }
    }

    /// <summary>The calls held, their remarks, and the audit rows that say calls were deleted.</summary>
    private async Task<(int Calls, int Remarks, int Deletions)> HeldAsync()
    {
        await using var db = Database.CreateAppContext();
        return (await db.CallsForService.IgnoreQueryFilters().CountAsync(), await db.CallRemarks.CountAsync(),
            await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync(a => a.EventType == "SystemCallsDeleted"));
    }

    /// <summary>Waits until the deletion waits for the lock another transaction holds; fails if it ended without waiting.</summary>
    private async Task UntilTheCleanerWaitsAsync(Task cleaning)
    {
        await using var db = Database.CreateAppContext();
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (await db.Database.SqlQueryRaw<int>(
                   "SELECT COUNT(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' "
                   + "AND query LIKE 'DELETE FROM \"CallsForService\"%'").SingleAsync(guard.Token) == 0)
        {
            Assert.False(cleaning.IsCompleted, "The cleaner ended without waiting for the report being started.");
            await Task.Delay(20, guard.Token);
        }
    }

    private InterfaceContentCleaner Cleaner() => new(
        _services!, new StartedLifetime(), Options.Create(new InterfaceContentCleanerOptions()), _time, NullLogger<InterfaceContentCleaner>.Instance);

    private async Task<string[]> ListedAsync(RecordAccess access, GetCallsPageQuery? query = null)
    {
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId),
            new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(access));
        var page = await new GetCallsPageHandler(db, new TestTenantProvider(Database.TenantId, Database.AgencyId)).Handle(query ?? new(), CancellationToken.None);
        Assert.Equal(page.Items.Count, page.TotalCount);
        return page.Items.Select(c => c.CallNumber).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<Guid> LinkAsync(string callNumber, RecordRestrictions restrictions)
    {
        await using var db = Database.CreateAppContext();
        var incident = await StartReportAsync(db, callNumber);
        // Through the ledger, as a person marks it: the stamper works out the flags in the save.
        if (restrictions != RecordRestrictions.None)
            db.Set<RecordRestriction>().Add(RecordRestriction.Apply(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incident.Id, restrictions, "Under review.", Admin, Now));
        await db.SaveChangesAsync();
        return incident.Id;
    }

    /// <summary>Saves a report started from the call, and its link, through <paramref name="db"/>.</summary>
    private async Task<Incident> StartReportAsync(AppDbContext db, string callNumber)
    {
        var call = await db.CallsForService.SingleAsync(c => c.CallNumber == callNumber);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "I-" + callNumber, LocalNum = string.Empty },
        });
        db.Incidents.Add(incident);
        db.CallIncidentLinks.Add(new CallIncidentLink(call, incident, Admin, Now));
        await db.SaveChangesAsync();
        return incident;
    }

    private async Task<int> WaitingAsync()
    {
        await using var db = Database.CreateAppContext();
        return await db.InterfaceMessages.IgnoreQueryFilters().CountAsync(m => m.Outcome == InterfaceMessageOutcome.Waiting);
    }

    private InboundMessageWorker Worker() => new(
        _services!, new StartedLifetime(), Options.Create(new InboundMessageWorkerOptions()), _time, NullLogger<InboundMessageWorker>.Instance);

    /// <summary>A live connection to the file importer, its mapping live, THEFT general and RUNAWAY about a child.</summary>
    private async Task<InterfaceConnection> DispatchAsync()
    {
        var connection = InterfaceConnection.Create(Database.TenantId, Database.AgencyId, CadFileImportConnector.ConnectorKey, "Dispatch", Admin, Now);
        connection.StartTesting([], Admin, Now);
        connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.ReceivesNothing, false, false, false, Admin, DateOnly.FromDateTime(Now), Now));
        var type = InterfaceMessageTypes.CallForService;
        var mapping = InterfaceMapping.Draft(Database.TenantId, Database.AgencyId, connection.Id, type.Key, type.Version, 1, Lines, null, Admin, Now);
        mapping.PutLive(false, Admin, Now);
        await using var db = Database.CreateAppContext();
        db.InterfaceConnections.Add(connection);
        db.InterfaceMappings.Add(mapping);
        foreach (var (theirs, ours) in new[] { ("THEFT", CallForServiceMessage.GeneralType), ("RUNAWAY", CallForServiceMessage.AboutChildType) })
            db.InterfaceCrosswalkEntries.Add(InterfaceCrosswalkEntry.Answered(Database.TenantId, Database.AgencyId, InterfaceCrosswalkOwnerKind.Connection,
                connection.Id, CallForServiceMessage.TypeListKey, theirs, InterfaceCrosswalkDisposition.MapTo, ours, Admin, Now));
        await db.SaveChangesAsync();
        return connection;
    }

    private async Task ReceiveAsync(InterfaceConnection connection, IEnumerable<string> calls)
    {
        await using var db = Database.CreateAppContext();
        await InterfaceMessageStore.ReceiveBatchAsync(db, _keys.Protector, _services!.GetRequiredService<IInterfaceConnectorRegistry>(), connection,
            InterfaceMessageTypes.CallForService, calls.Select(c => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(c)).ToList(),
            InterfaceHandedInBy.Person(Admin), Now, CancellationToken.None);
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
