using System.Diagnostics;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4: every read now writes its access row, and on the production SQLite provider writes are serialized.
/// Many sessions reading at once against a file database while others save reports, with the production writer (a
/// context of its own per row), must all be audited and none refused for want of the audit log (D9).
/// </summary>
[Collection(AuditWriterTiming.Name)]
public sealed class AccessAuditLoadTests(ITestOutputHelper output) : IDisposable
{
    private const int Sessions = 20;
    private const int ReadsPerSession = 10;
    // One: concurrent creates race for the next record number, which is not what this measures.
    private const int Writers = 1;

    private readonly string _directory = Directory.CreateTempSubdirectory("audit-load-").FullName;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    [Fact]
    public async Task Concurrent_reads_are_all_audited_and_none_is_refused()
    {
        var connectionString = $"Data Source={Path.Combine(_directory, "app.db")};Cache=Shared;Foreign Keys=True";
        await using var provider = Build(connectionString);
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

        var incidents = new List<long>();
        for (var i = 0; i < Sessions; i++)
            incidents.Add(await Send(provider, new CreateIncidentCommand(new IncidentDetails { Description = $"Theft {i}", IncidentNum = "", LocalNum = "" })));

        var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
        var failures = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var watch = Stopwatch.StartNew();

        // Officers saving reports while others read: SQLite has one writer, so the access rows queue behind these.
        using var stopWriting = new CancellationTokenSource();
        var writes = 0;
        var writers = Enumerable.Range(0, Writers).Select(writer => Task.Run(async () =>
        {
            while (!stopWriting.IsCancellationRequested)
            {
                try
                {
                    await Send(provider, new CreateIncidentCommand(new IncidentDetails { Description = $"Burglary {writer}", IncidentNum = "", LocalNum = "" }));
                    Interlocked.Increment(ref writes);
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
        })).ToList();

        // The reads start once a save has gone through, so they always run beside a writer, however slow the machine.
        var started = Stopwatch.StartNew();
        while (Volatile.Read(ref writes) == 0 && failures.IsEmpty && started.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(10);

        await Task.WhenAll(Enumerable.Range(0, Sessions).Select(session => Task.Run(async () =>
        {
            for (var read = 0; read < ReadsPerSession; read++)
            {
                var started = Stopwatch.GetTimestamp();
                try
                {
                    await Send(provider, new GetIncidentByRecordNumberQuery(incidents[(session + read) % incidents.Count]));
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
                latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        })));

        watch.Stop();
        await stopWriting.CancelAsync();
        await Task.WhenAll(writers);

        var ordered = latencies.Order().ToList();
        var p95 = ordered[(int)(ordered.Count * 0.95)];
        output.WriteLine($"{ordered.Count} reads in {watch.ElapsedMilliseconds} ms beside {writes} saves; " +
                         $"p50 {ordered[ordered.Count / 2]:F1} ms, p95 {p95:F1} ms, max {ordered[^1]:F1} ms");

        Assert.Empty(failures);
        Assert.True(writes > 0, "the writers never ran");
        // A guard against waits of seconds (a lock held for the provider's 30 s default), not the target, which the
        // output above reports: a shared CI runner is slower than the server.
        Assert.True(p95 < 1000, $"p95 {p95:F1} ms");
        using var check = provider.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(Sessions * ReadsPerSession, await db.AuditLogReadModels.CountAsync(a => a.Category == "View"));
    }

    private ServiceProvider Build(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IncidentFactory>();
        services.AddApplication();
        // As the host registers them: a context of its own per access row.
        services.AddScoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>();
        services.AddScoped<IAuditWriter, AppDbContextAuditWriter>();
        // A session per scope, so no read is coalesced away and every one writes its row.
        services.AddScoped<IAuditOrigin, FreshSession>();
        return services.BuildServiceProvider();
    }

    private static async Task<T> Send<T>(IServiceProvider provider, IRequest<T> request)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A pooled handle can outlive the test briefly; the temp directory is cleaned up by the OS.
        }
    }

    private sealed class FreshSession : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "192.0.2.1";
        public string? SessionId { get; } = Guid.NewGuid().ToString("N");
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
