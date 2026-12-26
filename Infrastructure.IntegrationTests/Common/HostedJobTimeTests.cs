using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Names;
using Shared.Infrastructure.Vehicles;

namespace Infrastructure.IntegrationTests.Common;

/// <summary>
/// A background job's times come from host settings. One that <see cref="Task.Delay(TimeSpan)"/> would refuse (the job would
/// end), or that would have the job run without a break, is logged and replaced by the job's default.
/// </summary>
public sealed class HostedJobTimeTests
{
    private readonly List<(LogLevel Level, string Message)> _lines = [];

    [Theory]
    [InlineData("-00:00:05", "00:00:00")]
    [InlineData("60.00:00:00", "60.00:00:00")]
    public async Task The_citation_vehicle_indexer_uses_its_defaults_for_times_out_of_range(string initialDelay, string interval)
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = new CitationVehicleIndexerService(
            provider,
            Options.Create(new CitationVehicleIndexerOptions { InitialDelay = TimeSpan.Parse(initialDelay), Interval = TimeSpan.Parse(interval) }),
            Logger<CitationVehicleIndexerService>());

        Assert.Equal((TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(15)), job.Times);
        AssertLogged("CitationVehicleIndexer:InitialDelay", "CitationVehicleIndexer:Interval");
        await AssertStartsAndStopsAsync(job);
    }

    [Theory]
    [InlineData("-00:00:05", "00:00:00")]
    [InlineData("60.00:00:00", "60.00:00:00")]
    public async Task The_duplicate_name_scan_uses_its_defaults_for_times_out_of_range(string initialDelay, string interval)
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = new NameDuplicateScanService(
            provider,
            Options.Create(new NameDuplicateScanOptions { InitialDelay = TimeSpan.Parse(initialDelay), Interval = TimeSpan.Parse(interval) }),
            Logger<NameDuplicateScanService>());

        Assert.Equal((TimeSpan.FromMinutes(2), TimeSpan.FromHours(1)), job.Times);
        AssertLogged("NameDuplicateScan:InitialDelay", "NameDuplicateScan:Interval");
        await AssertStartsAndStopsAsync(job);
    }

    [Theory]
    [InlineData("-01:00:00")]
    [InlineData("00:00:00")]
    [InlineData("60.00:00:00")]
    public async Task The_interface_content_cleaner_uses_its_default_for_a_time_out_of_range(string interval)
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var lifetime = new NotYetStarted();
        using var job = new InterfaceContentCleaner(
            provider,
            lifetime,
            Options.Create(new InterfaceContentCleanerOptions { Interval = TimeSpan.Parse(interval) }),
            TimeProvider.System,
            Logger<InterfaceContentCleaner>());

        Assert.Equal(TimeSpan.FromHours(1), job.Interval);
        AssertLogged("Interfaces:ContentCleaner:Interval");
        await AssertStartsAndStopsAsync(job);
    }

    [Fact]
    public async Task Times_at_the_ends_of_the_range_are_used_as_they_are()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = new NameDuplicateScanService(
            provider,
            Options.Create(new NameDuplicateScanOptions { InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromMinutes(1) }),
            Logger<NameDuplicateScanService>());
        using var longest = new CitationVehicleIndexerService(
            provider,
            Options.Create(new CitationVehicleIndexerOptions { InitialDelay = TimeSpan.FromDays(7), Interval = TimeSpan.FromDays(7) }),
            Logger<CitationVehicleIndexerService>());

        Assert.Equal((TimeSpan.Zero, TimeSpan.FromMinutes(1)), job.Times);
        Assert.Equal((TimeSpan.FromDays(7), TimeSpan.FromDays(7)), longest.Times);
        Assert.Empty(_lines);
    }

    private CourtOrderExecutorServices.RecordingLogger<T> Logger<T>() => new(_lines);

    private void AssertLogged(params string[] settings)
    {
        Assert.Equal(settings.Length, _lines.Count);
        Assert.All(settings, setting =>
            Assert.Single(_lines, line => line.Level == LogLevel.Error && line.Message.StartsWith($"{setting} is ", StringComparison.Ordinal)));
    }

    private static async Task AssertStartsAndStopsAsync(BackgroundService job)
    {
        await job.StartAsync(CancellationToken.None);
        await job.StopAsync(CancellationToken.None);
        Assert.False(job.ExecuteTask!.IsFaulted);
    }

    private sealed class NotYetStarted : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _never = new();

        public CancellationToken ApplicationStarted => _never.Token;
        public CancellationToken ApplicationStopping => _never.Token;
        public CancellationToken ApplicationStopped => _never.Token;

        public void StopApplication()
        {
        }

        public void Dispose() => _never.Dispose();
    }
}
