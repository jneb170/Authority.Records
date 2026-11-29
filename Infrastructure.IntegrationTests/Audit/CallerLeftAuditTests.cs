using System.Collections.Concurrent;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4, QA on PostgreSQL (29 November): closing a Blazor tab while its page loads makes Blazor dispose the
/// circuit's scope, and the contexts the page's requests read through with it, while those requests still run. Each
/// failure used to raise a CJIS AU-5 critical, because the access row's writer built its context from the disposed
/// scope. Through the real pipeline and the host's writer: such a request is recorded as cancelled, from a scope of the
/// writer's own, with no alert; a row that cannot be written still raises one.
/// </summary>
public sealed class CallerLeftAuditTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Gate _gate = new();
    private readonly ServiceProvider _provider;

    public CallerLeftAuditTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_logs));
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext>(_ => new TestCurrentUser([]));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IncidentFactory>();
        services.AddApplication();
        // The host's writer: an AppDbContext of its own options, through the owned-context factory.
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>();
        services.AddScoped<IAuditWriter, AppDbContextAuditWriter>();
        services.AddScoped<IAuditOrigin, CircuitOrigin>();
        services.AddSingleton(_gate);
        services.AddTransient<IRequestHandler<ReadWhileTheTabCloses, string?>, ReadWhileTheTabClosesHandler>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_read_whose_circuit_closed_under_it_is_recorded_as_cancelled_with_no_alert()
    {
        var recordNumber = await CreateIncidentAsync();

        // The page's read starts in the circuit's scope.
        var circuit = _provider.CreateAsyncScope();
        var origin = (CircuitOrigin)circuit.ServiceProvider.GetRequiredService<IAuditOrigin>();
        var sending = circuit.ServiceProvider.GetRequiredService<ISender>().Send(new ReadWhileTheTabCloses(recordNumber));
        await _gate.Started.Task;

        // The tab closes: the circuit is marked closed, then Blazor disposes its scope with the read still running.
        origin.CallerLeft = true;
        await circuit.DisposeAsync();
        _gate.Release.SetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => sending);
        var row = Assert.Single(await AccessRowsAsync(nameof(ReadWhileTheTabCloses)));
        Assert.Equal(AuditOutcomes.Cancelled, row.Outcome);
        Assert.Equal("Information", row.Severity);
        Assert.Equal(recordNumber, row.RecordNumber);
        Assert.Equal((_agencyId, _userId), (row.AgencyId!.Value, row.UserId!.Value));
        using var payload = JsonDocument.Parse(row.Payload!);
        Assert.Equal(nameof(ObjectDisposedException), payload.RootElement.GetProperty("Error").GetString());
        Assert.True(payload.RootElement.GetProperty("CallerLeft").GetBoolean());
        Assert.Empty(_logs.Critical);
    }

    [Fact]
    public async Task The_writer_writes_after_the_scope_it_was_resolved_in_is_disposed()
    {
        IAuditWriter writer;
        await using (var circuit = _provider.CreateAsyncScope())
            writer = circuit.ServiceProvider.GetRequiredService<IAuditWriter>();

        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View),
            ActionType = nameof(AuditKind.View),
            EventType = nameof(GetIncidentByRecordNumberQuery),
            RequestName = nameof(GetIncidentByRecordNumberQuery),
            Outcome = AuditOutcomes.Cancelled,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            UserId = _userId,
            Source = AuditSources.Web,
            Message = "Cancelled: view (GetIncidentByRecordNumberQuery).",
        };
        await writer.WriteAsync(entry, CancellationToken.None);

        Assert.Single(await AccessRowsAsync(nameof(GetIncidentByRecordNumberQuery)));
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_still_raises_the_alert_and_refuses_the_read()
    {
        // A real audit loss, with the caller still there: the audit table is gone.
        var recordNumber = await CreateIncidentAsync();
        await using (var drop = new SqliteCommand("DROP TABLE AuditTrailEntries", _connection))
            await drop.ExecuteNonQueryAsync();

        await using var scope = _provider.CreateAsyncScope();
        await Assert.ThrowsAsync<AuditUnavailableException>(() =>
            scope.ServiceProvider.GetRequiredService<ISender>().Send(new GetIncidentByRecordNumberQuery(recordNumber)));

        var alert = Assert.Single(_logs.Critical);
        Assert.Contains("CJIS AU-5", alert);
    }

    private async Task<long> CreateIncidentAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(
            new CreateIncidentCommand(new IncidentDetails { Description = "Burglary of a habitation", IncidentNum = "", LocalNum = "" }));
    }

    private async Task<List<AuditLogReadModel>> AccessRowsAsync(string requestName)
    {
        await using var scope = _provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogReadModels.AsNoTracking().Where(a => a.RequestName == requestName).ToListAsync();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>The origin of a Blazor circuit: <see cref="CallerLeft"/> is what <c>CircuitCloseHandler</c> sets.</summary>
    private sealed class CircuitOrigin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "198.51.100.7";
        public string? SessionId => "sid-42";
        public bool CallerLeft { get; set; }
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _critical = new();

        public IReadOnlyCollection<string> Critical => _critical;

        public ILogger CreateLogger(string categoryName) => new Logger(_critical);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> critical) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Critical)
                    critical.Enqueue(formatter(state, exception));
            }
        }
    }
}

/// <summary>Lets a test close the "tab" while a read is running.</summary>
public sealed class Gate
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>A page's read that waits, mid-request, for the test to close the circuit under it.</summary>
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(RecordNumber))]
public sealed record ReadWhileTheTabCloses(long RecordNumber) : IRequest<string?>;

public sealed class ReadWhileTheTabClosesHandler(Gate gate, IApplicationDbContext db) : IRequestHandler<ReadWhileTheTabCloses, string?>
{
    public async Task<string?> Handle(ReadWhileTheTabCloses request, CancellationToken cancellationToken)
    {
        gate.Started.SetResult();
        await gate.Release.Task;
        // The context was disposed with the circuit's scope: EF Core throws, as it does in the app.
        return await db.Incidents.Where(i => i.RecordNumber == request.RecordNumber).Select(i => i.Description).FirstOrDefaultAsync(cancellationToken);
    }
}
