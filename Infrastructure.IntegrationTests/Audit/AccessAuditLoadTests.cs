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
/// Many sessions reading at once against a file database, with the production writer (a context of its own per row),
/// must all be audited and none refused for want of the audit log (D9).
/// </summary>
public sealed class AccessAuditLoadTests(ITestOutputHelper output) : IDisposable
{
    private const int Sessions = 20;
    private const int ReadsPerSession = 10;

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
        var ordered = latencies.Order().ToList();
        output.WriteLine($"{ordered.Count} reads in {watch.ElapsedMilliseconds} ms; p50 {ordered[ordered.Count / 2]:F1} ms, " +
                         $"p95 {ordered[(int)(ordered.Count * 0.95)]:F1} ms, max {ordered[^1]:F1} ms");

        Assert.Empty(failures);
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
