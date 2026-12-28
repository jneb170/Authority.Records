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
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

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
        await AssertStillWaitingAsync(job);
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
        await AssertStillWaitingAsync(job);
    }

    [Fact]
    public async Task The_citation_vehicle_indexer_waits_the_default_interval_after_a_pass()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var passed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var job = new CitationVehicleIndexerService(
            provider,
            Options.Create(new CitationVehicleIndexerOptions { InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromDays(60) }),
            Logger<CitationVehicleIndexerService>(passed));

        await AssertWaitsAfterAPassAsync(job, passed.Task);
    }

    [Fact]
    public async Task The_duplicate_name_scan_waits_the_default_interval_after_a_pass()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var passed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var job = new NameDuplicateScanService(
            provider,
            Options.Create(new NameDuplicateScanOptions { InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromDays(60) }),
            Logger<NameDuplicateScanService>(passed));

        await AssertWaitsAfterAPassAsync(job, passed.Task);
    }

    [Theory]
    [InlineData("-01:00:00")]
    [InlineData("00:00:00")]
    [InlineData("60.00:00:00")]
    public async Task The_interface_content_cleaner_uses_its_default_for_a_time_out_of_range(string interval)
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var lifetime = new Started();
        var time = new TimerRecorder();
        using var job = new InterfaceContentCleaner(
            provider,
            lifetime,
            Options.Create(new InterfaceContentCleanerOptions { Interval = TimeSpan.Parse(interval) }),
            time,
            Logger<InterfaceContentCleaner>());

        Assert.Equal(TimeSpan.FromHours(1), job.Interval);
        AssertLogged("Interfaces:ContentCleaner:Interval");

        // With no database the pass fails and is logged; the wait after it is the timer's.
        await job.StartAsync(CancellationToken.None);
        await Task.WhenAny(time.FirstWait, job.ExecuteTask!).WaitAsync(Guard);
        Assert.True(time.FirstWait.IsCompleted, job.ExecuteTask!.Exception?.ToString());
        Assert.Equal(TimeSpan.FromHours(1), await time.FirstWait);
        await job.StopAsync(CancellationToken.None);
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

    private void AssertLogged(params string[] settings)
    {
        Assert.Equal(settings.Length, _lines.Count);
        Assert.All(settings, setting =>
            Assert.Single(_lines, line => line.Level == LogLevel.Error && line.Message.StartsWith($"{setting} is ", StringComparison.Ordinal)));
    }

    /// <summary>A job that took a delay out of range ends at once; a sound one is still waiting out its first.</summary>
    private static async Task AssertStillWaitingAsync(BackgroundService job)
    {
        await job.StartAsync(CancellationToken.None);
        await Task.WhenAny(job.ExecuteTask!, Task.Delay(TimeSpan.FromMilliseconds(500)));
        Assert.False(job.ExecuteTask!.IsCompleted, job.ExecuteTask.Exception?.ToString());
        await job.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// Waits for the first pass, then stops the job. <see cref="Task.Delay(TimeSpan, CancellationToken)"/> refuses a time out
    /// of range even when already cancelled, so a job that waited on the setting's own interval ends faulted.
    /// </summary>
    private static async Task AssertWaitsAfterAPassAsync(BackgroundService job, Task passed)
    {
        await job.StartAsync(CancellationToken.None);
        await passed.WaitAsync(Guard);
        await job.StopAsync(CancellationToken.None);
        Assert.False(job.ExecuteTask!.IsFaulted, job.ExecuteTask.Exception?.ToString());
    }

    private CourtOrderExecutorServices.RecordingLogger<T> Logger<T>() => new(_lines);

    /// <summary>A logger that completes <paramref name="passed"/> when a pass says it could not list jurisdictions.</summary>
    private PassLogger<T> Logger<T>(TaskCompletionSource passed) => new(Logger<T>(), passed);

    private sealed class PassLogger<T>(ILogger<T> inner, TaskCompletionSource passed) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            inner.Log(logLevel, eventId, state, exception, formatter);
            if (formatter(state, exception).Contains("could not list jurisdictions", StringComparison.Ordinal))
                passed.TrySetResult();
        }
    }

    private sealed class TimerRecorder : TimeProvider
    {
        private readonly TaskCompletionSource<TimeSpan> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TimeSpan> FirstWait => _first.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _first.TrySetResult(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private sealed class Started : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
