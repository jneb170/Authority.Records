using Infrastructure.IntegrationTests.TestInfrastructure;
using Infrastructure.IntegrationTests.Common;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// The audit integrity services over two real databases (roadmap 1.4 PR 5): records and accounts, as production keeps them
/// apart, with the production interceptors (the row MAC on the records, the account audit on the accounts), the real
/// audit writer, and Data Protection that a test can lose. A restart builds the services again over the same databases.
/// </summary>
internal sealed class AuditIntegrityHarness : IAsyncDisposable
{
    private readonly Action<DbContextOptionsBuilder> _app;
    private readonly Action<DbContextOptionsBuilder> _auth;
    private readonly Func<ValueTask> _cleanup;

    private AuditIntegrityHarness(Action<DbContextOptionsBuilder> app, Action<DbContextOptionsBuilder> auth, Func<ValueTask> cleanup)
    {
        _app = app;
        _auth = auth;
        _cleanup = cleanup;
        Services = Build();
    }

    public static readonly Guid Jurisdiction = Guid.NewGuid();
    public static readonly Guid AgencyA = Guid.NewGuid();
    public static readonly Guid AgencyB = Guid.NewGuid();
    public static readonly Guid User = Guid.NewGuid();

    public IDataProtectionProvider Protection { get; private set; } = new EphemeralDataProtectionProvider();
    public Dictionary<string, string?> Settings { get; } = new();
    public TestClock Clock { get; } = new();
    public ServiceProvider Services { get; private set; }

    public AuditChainSealer Sealer => Services.GetRequiredService<AuditChainSealer>();
    public AuditChainVerifier Verifier => Services.GetRequiredService<AuditChainVerifier>();
    public AuditRetention Retention => Services.GetRequiredService<AuditRetention>();
    public AuditKeyRing Keys => Services.GetRequiredService<AuditKeyRing>();
    public AuditIdentifierKeyRing IdentifierKeys => Services.GetRequiredService<AuditIdentifierKeyRing>();
    public AuditUserNameKeyRing UserNameKeys => Services.GetRequiredService<AuditUserNameKeyRing>();
    public AuditCustodyKeyRing CustodyKeys => Services.GetRequiredService<AuditCustodyKeyRing>();
    public AuditIdentifierTokenizer Tokenizer => Services.GetRequiredService<AuditIdentifierTokenizer>();
    public IAuditIdentifierTokenLookup Lookup => Services.GetRequiredService<IAuditIdentifierTokenLookup>();
    public AuditAlertBook Alerts => Services.GetRequiredService<AuditAlertBook>();
    public AuditAlertMonitor AlertMonitor => Services.GetRequiredService<AuditAlertMonitor>();

    /// <summary>What the webhook received, and how it answers (roadmap 1.4 PR 5e).</summary>
    public WebhookRecorder Webhook { get; } = new();

    /// <summary>Both databases as SQLite files in a directory of their own.</summary>
    public static async Task<AuditIntegrityHarness> SqliteAsync()
    {
        var directory = Directory.CreateTempSubdirectory("audit-integrity-").FullName;
        var app = $"Data Source={Path.Combine(directory, "app.db")};Cache=Shared;Foreign Keys=True";
        var auth = $"Data Source={Path.Combine(directory, "auth.db")};Cache=Shared;Foreign Keys=True";
        var harness = new AuditIntegrityHarness(o => o.UseSqlite(app), o => o.UseSqlite(auth), () =>
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            return ValueTask.CompletedTask;
        });
        await harness.CreateDatabasesAsync();
        return harness;
    }

    /// <summary>Both databases on a PostgreSQL server, one database each, as production has them.</summary>
    public static async Task<AuditIntegrityHarness> PostgresAsync(string appConnection, string authConnection, Func<ValueTask> cleanup)
    {
        var harness = new AuditIntegrityHarness(o => o.UseNpgsql(appConnection), o => o.UseNpgsql(authConnection), cleanup);
        await harness.CreateDatabasesAsync();
        return harness;
    }

    private async Task CreateDatabasesAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var records = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await records.Database.EnsureCreatedAsync();
        TestAuditTombstones.CreateFunction(records);
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreatedAsync();
    }

    /// <summary>Drops and recreates the records database, as the demo's reset does; the accounts database is kept.</summary>
    public async Task RecreateRecordsDatabaseAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();
        TestAuditTombstones.CreateFunction(db);
    }

    /// <summary>
    /// Builds the services again over the same databases: a new process. With <paramref name="loseDataProtectionKeys"/>
    /// its Data Protection keys are new, so no key stored before can be read.
    /// </summary>
    public async Task RestartAsync(bool loseDataProtectionKeys = false)
    {
        await Services.DisposeAsync();
        if (loseDataProtectionKeys)
            Protection = new EphemeralDataProtectionProvider();
        Services = Build();
    }

    private ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(Settings).Build());
        services.AddSingleton(Protection);
        services.AddSingleton<TimeProvider>(Clock);

        services.AddSingleton<AuditKeyRing>();
        services.AddSingleton<AuditSealSignal>();
        services.AddSingleton<AuditRowMacInterceptor>();
        services.AddSingleton<AuditEpochService>();
        services.AddSingleton<AuditBreakReporter>();
        services.AddSingleton<AuditChainSealer>();
        services.AddSingleton<AuditChainVerifier>();
        services.AddSingleton<AuditRetention>();
        services.AddSingleton<IAuditTombstones, AuditTombstoner>();
        services.AddSingleton<AuditIdentifierKeyRing>();
        services.AddSingleton<AuditUserNameKeyRing>();
        services.AddSingleton<AuditCustodyKeyRing>();
        services.AddSingleton<AuditIdentifierTokenizer>();
        services.AddSingleton<IAuditIdentifierTokenLookup, AuditIdentifierTokenLookup>();
        services.AddSingleton<AuditAlertBook>();
        services.AddSingleton<AuditAlertWebhook>();
        services.AddSingleton<AuditAlertMonitor>();
        services.AddHttpClient(AuditAlertWebhook.ClientName).ConfigurePrimaryHttpMessageHandler(() => Webhook);

        services.AddDbContext<AppDbContext>((sp, o) =>
        {
            _app(o);
            o.AddInterceptors(sp.GetRequiredService<AuditRowMacInterceptor>());
        }, ServiceLifetime.Transient);
        services.AddScoped<AccountAuditInterceptor>();
        services.AddDbContext<AuthDbContext>((sp, o) =>
        {
            _auth(o);
            o.AddInterceptors(sp.GetRequiredService<AccountAuditInterceptor>());
        });
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new NoTenant());
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.Empty));
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddApplication();
        services.AddScoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>();
        services.AddScoped<AppDbContextAuditWriter>();
        services.Replace(ServiceDescriptor.Scoped<IAuditWriter, AlertingAuditWriter>());
        services.Replace(ServiceDescriptor.Scoped<IAuditIntegrity, AuditIntegrityService>());
        services.Replace(ServiceDescriptor.Singleton<IAuditIdentifierTokenizer>(sp => sp.GetRequiredService<AuditIdentifierTokenizer>()));
        return services.BuildServiceProvider();
    }

    /// <summary>Another process's services over the same databases, Data Protection keys and settings.</summary>
    public Task<SecondProcess> SecondProcessAsync() => Task.FromResult(new SecondProcess(Build()));

    internal sealed class SecondProcess(ServiceProvider services) : IAsyncDisposable
    {
        public async Task SealAllAsync()
        {
            var sealer = services.GetRequiredService<AuditChainSealer>();
            while (await sealer.SealBatchAsync(CancellationToken.None) > 0)
            {
            }
        }

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }

    /// <summary>Startup's step: the key ring and the epoch.</summary>
    public Task<AuditEpoch?> StartAsync(bool recordsDatabaseEmpty = false) =>
        Services.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty, CancellationToken.None);

    /// <summary>Startup's whole step, as <c>Program</c> runs it: the epoch, then the identifier, user-name and custody keys.</summary>
    public Task StartAllAsync(bool recordsDatabaseEmpty = false) =>
        AuditIntegrityStartup.RunAsync(Services, recordsDatabaseEmpty);

    /// <summary>Seals until nothing is left.</summary>
    public async Task SealAllAsync()
    {
        while (await Sealer.SealBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    public Task<AuditVerificationResult> VerifyAsync(bool full = false) => Verifier.VerifyAsync(full, CancellationToken.None);

    /// <summary>When the last access row this harness wrote occurred: each is at least a millisecond after it.</summary>
    private DateTime _lastAccessUtc;

    /// <summary>
    /// An access row through the application's writer, in an agency's chain (or the system's with no agency). Each occurs
    /// at least a millisecond after the one before: the sealer orders a chain by the time, cut to the millisecond, and then
    /// by the row's random id, so rows written within one millisecond would take their places at random.
    /// </summary>
    public async Task<Guid> WriteAccessAsync(
        Guid? agency, int subjects = 0, string message = "Viewed a thing.", string payload = "{\"Term\":\"Smith\"}", DateTime? at = null)
    {
        var occurredOnUtc = at ?? DateTime.UtcNow;
        if (occurredOnUtc < _lastAccessUtc.AddMilliseconds(1))
            occurredOnUtc = _lastAccessUtc.AddMilliseconds(1);
        _lastAccessUtc = occurredOnUtc;
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View),
            ActionType = nameof(AuditKind.View),
            EventType = "ViewThing",
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = occurredOnUtc,
            JurisdictionId = agency is null ? null : Jurisdiction,
            AgencyId = agency,
            UserId = User,
            Source = AuditSources.Web,
            ClientAddress = "198.51.100.7",
            SessionId = "sid-1",
            CorrelationId = Guid.NewGuid(),
            RequestName = "ViewThingQuery",
            DurationMs = 12,
            Message = message,
            Payload = payload,
            Subjects = Enumerable.Range(1, subjects).Select(n => new AuditSubject(AuditSubjects.Name, Guid.NewGuid(), n)).ToList(),
            ResultCount = subjects == 0 ? null : subjects,
        };
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(entry, CancellationToken.None);
        return entry.Id;
    }

    /// <summary>A change row saved through a records context, as a handler adds one.</summary>
    public async Task<Guid> WriteChangeAsync(DateTime? at = null)
    {
        var row = ChangeRow(at);
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>
    /// A row saved without the row MAC interceptor: what an image from before integrity wrote, or anyone writing to the
    /// records database directly.
    /// </summary>
    public async Task<Guid> InsertWithoutMacAsync(DateTime? at = null)
    {
        var row = ChangeRow(at);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        _app(options);
        await using var db = new AppDbContext(options.Options, new NoTenant(), new TestDomainEventDispatcher());
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>
    /// Many access rows with no MAC, as a records database from before integrity holds them: agency A's, three to each
    /// millisecond from <paramref name="from"/> (so a batch can end inside one), and every seventh with two listed subjects.
    /// </summary>
    public async Task<List<Guid>> InsertManyWithoutMacAsync(int count, DateTime from)
    {
        var ids = new List<Guid>(count);
        await using var db = RawRecords();
        for (var i = 0; i < count; i++)
        {
            var entry = new AuditAccessEntry
            {
                Category = AuditCategories.Of(AuditKind.View),
                ActionType = nameof(AuditKind.View),
                EventType = "ViewThing",
                Outcome = AuditOutcomes.Succeeded,
                Severity = "Information",
                OccurredOnUtc = from.AddMilliseconds(i / 3),
                JurisdictionId = Jurisdiction,
                AgencyId = AgencyA,
                UserId = User,
                Source = AuditSources.Web,
                SessionId = "sid-legacy",
                CorrelationId = Guid.NewGuid(),
                RequestName = "ViewThingQuery",
                Message = $"Viewed thing {i}.",
                Payload = "{}",
                Subjects = i % 7 == 0
                    ? [new AuditSubject(AuditSubjects.Name, Guid.NewGuid(), i), new AuditSubject(AuditSubjects.Incident, null, 10_000 + i)]
                    : [],
            };
            var row = AuditLogReadModel.CreateAccess(entry, "Officer Tester", includeSubjects: true);
            db.AuditLogReadModels.Add(row);
            ids.Add(row.Id);
        }
        await db.SaveChangesAsync();
        return ids;
    }

    /// <summary>Replaces content as the court order executor asks for it: in a transaction of the records context, committed after.</summary>
    public async Task<IReadOnlyList<AuditTombstoneCount>> TombstoneAsync(AuditTombstoneRequest request)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var counts = await scope.ServiceProvider.GetRequiredService<IAuditTombstones>().ReplaceAsync(db, request, CancellationToken.None);
        await transaction.CommitAsync();
        return counts;
    }

    private static AuditLogReadModel ChangeRow(DateTime? at) => AuditLogReadModel.Create(
        Guid.NewGuid(), Guid.NewGuid(), "IncidentUpdatedDomainEvent", "Information", at ?? DateTime.UtcNow, Jurisdiction,
        Guid.NewGuid(), 3, "Incident", "Updated", User, "Incident 10023 updated.", "{\"Summary\":\"Burglary\"}",
        userDisplayName: "Officer Tester", agencyId: AgencyA);

    /// <summary>A records context with no interceptor, for reading and for tampering as someone with the database would.</summary>
    public AppDbContext RawRecords()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        _app(options);
        return new AppDbContext(options.Options, new NoTenant(), new TestDomainEventDispatcher());
    }

    /// <summary>An accounts context with no interceptor.</summary>
    public AuthDbContext RawAccounts()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>();
        _auth(options);
        return new AuthDbContext(options.Options);
    }

    public async Task<AuditLogReadModel> RowAsync(Guid id)
    {
        await using var db = RawRecords();
        return await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    public async Task<List<AuditChainBreak>> BreaksAsync()
    {
        await using var auth = RawAccounts();
        return await auth.AuditChainBreaks.AsNoTracking().OrderBy(b => b.ChainId).ThenBy(b => b.Sequence).ToListAsync();
    }

    public async Task<List<AuditLogReadModel>> IntegrityRowsAsync(string? action = null)
    {
        await using var db = RawRecords();
        return await db.AuditLogReadModels.AsNoTracking()
            .Where(r => r.Category == AuditCategories.Integrity && (action == null || r.ActionType == action))
            .ToListAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await _cleanup();
    }

    /// <summary>No user and no agency; background work sets the jurisdiction, as the host's providers let it.</summary>
    private sealed class NoTenant : ITenantProvider
    {
        private Guid _jurisdictionId;

        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetJurisdictionId() => _jurisdictionId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) => _jurisdictionId = jurisdictionId;
    }
}

/// <summary>A clock a test moves.</summary>
internal sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A webhook receiver for the tests: records each post's body, and answers as told.</summary>
internal sealed class WebhookRecorder : HttpMessageHandler
{
    public List<(Uri Uri, string Body)> Posts { get; } = [];
    public System.Net.HttpStatusCode Answer { get; set; } = System.Net.HttpStatusCode.OK;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Posts)
            Posts.Add((request.RequestUri!, body));
        return new HttpResponseMessage(Answer);
    }

    // Handed to each client the factory builds; kept for the harness's lifetime.
    protected override void Dispose(bool disposing)
    {
    }
}
