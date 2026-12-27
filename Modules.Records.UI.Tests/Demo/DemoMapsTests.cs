using System.Collections.Concurrent;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's Google Maps key (<c>Demo:GoogleMapsApiKey</c>): written to the demo region at a fresh database's start and at a
/// kept one's, left as it is with the setting empty, and in no log line or audit row.
/// </summary>
public sealed class DemoMapsTests
{
    private const string FirstKey = "fake-maps-key-first";
    private const string SecondKey = "fake-maps-key-second";

    [Fact]
    public async Task The_configured_key_is_written_on_a_fresh_and_a_kept_database_and_never_logged_or_audited()
    {
        await using var host = new Host();
        await host.InitializeAsync();
        Assert.Equal(FirstKey, await host.StoredKeyAsync());

        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration[DemoMaps.ApiKeyConfigKey] = SecondKey;
        await host.SeedAgainAsync();
        Assert.Equal(SecondKey, await host.StoredKeyAsync());

        configuration[DemoMaps.ApiKeyConfigKey] = " ";
        await host.SeedAgainAsync();
        Assert.Equal(SecondKey, await host.StoredKeyAsync());

        // A save that fails, with the key in what it throws: the start goes on, and the log names the failure's type only.
        configuration[DemoMaps.ApiKeyConfigKey] = FirstKey;
        host.Handler.Fail = true;
        await host.SeedAgainAsync();
        Assert.Equal(SecondKey, await host.StoredKeyAsync());
        Assert.Contains(host.Logs.Lines, l => l.Contains("maps key", StringComparison.Ordinal) && l.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));

        var rows = await host.KeyChangeRowsAsync();
        Assert.Equal(["Google Maps key replaced.", "Google Maps key set."], rows.Select(r => r.Message).Order());
        Assert.All(rows, r => Assert.DoesNotContain("fake-maps-key", r.Payload));
        Assert.Contains(host.Logs.Lines, l => l.Contains("Demo account ready", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains("fake-maps-key", StringComparison.Ordinal));
    }

    private sealed class Host : ApiTestHost
    {
        public AllLevels Logs { get; } = new();

        public Switch Handler { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting(DemoMaps.ApiKeyConfigKey, FirstKey);
            builder.ConfigureLogging(logging =>
                logging.AddProvider(Logs).AddFilter<AllLevels>(null, LogLevel.Debug));
            builder.ConfigureTestServices(services =>
                services.AddTransient<IRequestHandler<UpdateJurisdictionGoogleMapsApiKeyCommand>>(sp => new FailableHandler(
                    Handler, ActivatorUtilities.CreateInstance<UpdateJurisdictionGoogleMapsApiKeyHandler>(sp))));
        }

        public Task SeedAgainAsync() =>
            DemoSeeder.SeedAsync(Services, Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoMapsTests)));

        public async Task<string?> StoredKeyAsync()
        {
            using var scope = Services.CreateScope();
            var jurisdictionId = await JurisdictionIdAsync(scope.ServiceProvider);
            var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return (await app.JurisdictionConfigurations.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(c => c.JurisdictionId == jurisdictionId)).GoogleMapsApiKey;
        }

        public async Task<List<(string Message, string Payload)>> KeyChangeRowsAsync()
        {
            using var scope = Services.CreateScope();
            var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await app.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.EventType == "JurisdictionGoogleMapsKeyChanged")
                .ToListAsync();
            return [.. rows.Select(r => (r.Message, r.Payload))];
        }

        private static async Task<Guid> JurisdictionIdAsync(IServiceProvider sp)
        {
            var auth = sp.GetRequiredService<AuthDbContext>();
            return (await auth.Agencies.AsNoTracking().SingleAsync(a => a.Code == DemoUserDefaults.AgencyCode)).JurisdictionId;
        }
    }

    private sealed class Switch
    {
        public bool Fail { get; set; }
    }

    private sealed class FailableHandler(Switch state, IRequestHandler<UpdateJurisdictionGoogleMapsApiKeyCommand> inner)
        : IRequestHandler<UpdateJurisdictionGoogleMapsApiKeyCommand>
    {
        public Task Handle(UpdateJurisdictionGoogleMapsApiKeyCommand request, CancellationToken cancellationToken) =>
            state.Fail ? throw new InvalidOperationException($"Could not save {request.ApiKey}.") : inner.Handle(request, cancellationToken);
    }

    private sealed class AllLevels : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(_lines);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(formatter(state, exception) + exception);
        }
    }
}
