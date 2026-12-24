using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// The deployed host starts every background service that is written. It did not start the outbox cleanup: written, tested
/// and configured, the service was never registered, so delivered messages were kept for good, and no test noticed (the test
/// hosts remove the hosted services).
/// </summary>
public sealed class HostedServiceRegistrationTests
{
    /// <summary>Written, and not started by the host these tests build, and why.</summary>
    private static readonly Dictionary<Type, string> NotStartedHere = new()
    {
        [typeof(DemoVisitorCleanupService)] = "Registered only with the demo on, which the test host has off.",
        [typeof(NorthlineCadSimulator)] = "Registered only with the demo on, which the test host has off.",
        [typeof(CountyJailSimulator)] = "Registered only with the demo on, which the test host has off.",
    };

    [Fact]
    public async Task The_host_starts_every_hosted_service_once()
    {
        var host = new HostedServiceCapturingHost();
        List<Type> started;
        try
        {
            var services = host.Services;
            // The outbox processor is registered through a factory that hands out its singleton: made here, not started.
            started = [.. host.Registrations.Select(d => d.ImplementationType ?? d.ImplementationFactory!(services).GetType())];
        }
        finally
        {
            await ((IAsyncLifetime)host).DisposeAsync(); // closes the in-memory databases too
        }

        var written = new[] { typeof(AppDbContext).Assembly, typeof(Program).Assembly }
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHostedService).IsAssignableFrom(t))
            .ToHashSet();

        Assert.Contains(typeof(OutboxCleanupService), started);
        Assert.Equal(
            written.Except(NotStartedHere.Keys).Select(t => t.FullName).Order(StringComparer.Ordinal),
            started.Where(written.Contains).Select(t => t.FullName).Order(StringComparer.Ordinal));
    }

    /// <summary>Production logs warnings and errors only, but what the outbox cleanup deletes is gone for good: its count is logged.</summary>
    [Fact]
    public async Task Production_logs_what_the_outbox_cleanup_deletes()
    {
        var host = new ApiTestHost();
        try
        {
            var loggers = host.Services.GetRequiredService<ILoggerFactory>();
            Assert.True(loggers.CreateLogger<OutboxCleanupProcessor>().IsEnabled(LogLevel.Information));
            Assert.False(loggers.CreateLogger<OutboxProcessor>().IsEnabled(LogLevel.Information));
        }
        finally
        {
            await ((IAsyncLifetime)host).DisposeAsync();
        }
    }

    private sealed class HostedServiceCapturingHost : ApiTestHost
    {
        public List<ServiceDescriptor> Registrations { get; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Before ApiTestHost removes them.
            builder.ConfigureTestServices(services => Registrations.AddRange(services.Where(d => d.ServiceType == typeof(IHostedService))));
            base.ConfigureWebHost(builder);
        }
    }
}
