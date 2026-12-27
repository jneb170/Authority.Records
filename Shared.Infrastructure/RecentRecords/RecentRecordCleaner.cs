using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.RecentRecords;

/// <summary>Settings for <see cref="RecentRecordCleaner"/>, section <c>RecentRecords:Cleaner</c>.</summary>
public sealed class RecentRecordCleanerOptions
{
    public const string SectionName = "RecentRecords:Cleaner";

    public bool Enabled { get; init; } = true;

    /// <summary>Wait after startup before the first pass, so migrations and the rebuild settle first.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Deletes what is past its days on the users' lists of recently opened records (roadmap 5.1), once a day, by each agency's own
/// setting. The list itself never shows a row past its days, so this decides only how long the row lies in the database, an
/// account's that no longer signs in among them. Register it in one host only (the UI host).
/// </summary>
public sealed class RecentRecordCleaner : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly RecentRecordCleanerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RecentRecordCleaner> _logger;

    public RecentRecordCleaner(
        IServiceProvider services, IOptions<RecentRecordCleanerOptions> options, TimeProvider time, ILogger<RecentRecordCleaner> logger)
    {
        _services = services;
        _options = options.Value;
        _time = time;
        _logger = logger;

        var defaults = new RecentRecordCleanerOptions();
        Times = (
            HostedJobTime.InitialDelay(_options.InitialDelay, defaults.InitialDelay, $"{RecentRecordCleanerOptions.SectionName}:InitialDelay", logger),
            HostedJobTime.Interval(_options.Interval, defaults.Interval, $"{RecentRecordCleanerOptions.SectionName}:Interval", logger));
    }

    /// <summary>The times in use: the settings', or the default for one out of its range (<see cref="HostedJobTime"/>).</summary>
    internal (TimeSpan InitialDelay, TimeSpan Interval) Times { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        try
        {
            await Task.Delay(Times.InitialDelay, _time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Times.Interval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One pass over every agency with such rows. Returns how many it deleted; a failure is logged and tried at the next pass.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var deleted = 0;
        try
        {
            using var system = SystemAccess.Begin();
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = _time.GetUtcNow().UtcDateTime;

            // The filters are the signed-in user's, and nobody is signed in: each statement names its agency itself.
            var agencies = await db.RecentRecords.IgnoreQueryFilters().AsNoTracking()
                .Select(r => new { r.JurisdictionId, r.AgencyId })
                .Distinct()
                .ToListAsync(cancellationToken);
            var settings = await AgencySettings.ReadEveryAgencyAsync(
                db, [ConfigurationKeys.RecentRecordsDays], anyJurisdiction: true, cancellationToken);
            foreach (var agency in agencies)
            {
                var before = now.AddDays(-settings.For(agency.JurisdictionId, agency.AgencyId).EffectiveInt(ConfigurationKeys.RecentRecordsDays));
                deleted += await db.RecentRecords.IgnoreQueryFilters()
                    .Where(r => r.JurisdictionId == agency.JurisdictionId && r.AgencyId == agency.AgencyId && r.LastAtUtc < before)
                    .ExecuteDeleteAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The recent records cleanup could not finish. It will try again at the next pass.");
        }

        if (deleted > 0)
            _logger.LogInformation("Recent records: {Rows} rows past their days were deleted.", deleted);
        return deleted;
    }
}
