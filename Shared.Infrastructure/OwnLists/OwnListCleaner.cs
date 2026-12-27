using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.OwnLists;

/// <summary>Settings for <see cref="OwnListCleaner"/>, section <c>OwnLists:Cleaner</c>.</summary>
public sealed class OwnListCleanerOptions
{
    public const string SectionName = "OwnLists:Cleaner";

    public bool Enabled { get; init; } = true;

    /// <summary>Wait after startup before the first pass, so migrations and the rebuild settle first.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Deletes what is past its days on the lists a user has for themselves, once a day, by each agency's own settings: the records they
/// opened lately (roadmap 5.1), their notifications and their to-dos (4.4), a to-do that was ticked off among them. The lists
/// never show a row past its days, so this decides only how long the row lies in the database, an account's that no longer signs
/// in among them. Register it in one host only (the UI host).
/// </summary>
public sealed class OwnListCleaner : BackgroundService
{
    /// <summary>How long a to-do that was ticked off can still be brought back: the page that ticked it offers it until it is left.</summary>
    private static readonly TimeSpan TickedOffFor = TimeSpan.FromHours(1);

    private readonly IServiceProvider _services;
    private readonly OwnListCleanerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OwnListCleaner> _logger;

    public OwnListCleaner(
        IServiceProvider services, IOptions<OwnListCleanerOptions> options, TimeProvider time, ILogger<OwnListCleaner> logger)
    {
        _services = services;
        _options = options.Value;
        _time = time;
        _logger = logger;

        var defaults = new OwnListCleanerOptions();
        Times = (
            HostedJobTime.InitialDelay(_options.InitialDelay, defaults.InitialDelay, $"{OwnListCleanerOptions.SectionName}:InitialDelay", logger),
            HostedJobTime.Interval(_options.Interval, defaults.Interval, $"{OwnListCleanerOptions.SectionName}:Interval", logger));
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
            var agencies = await db.RecentRecords.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId })
                .Union(db.WorkNotices.IgnoreQueryFilters().Select(n => new { n.JurisdictionId, n.AgencyId }))
                .Union(db.OwnToDos.IgnoreQueryFilters().Select(t => new { t.JurisdictionId, t.AgencyId }))
                .ToListAsync(cancellationToken);
            var settings = await AgencySettings.ReadEveryAgencyAsync(
                db, [ConfigurationKeys.RecentRecordsDays, ConfigurationKeys.WorkNoticeDays, ConfigurationKeys.OwnToDoDays],
                anyJurisdiction: true, cancellationToken);
            foreach (var agency in agencies)
            {
                var own = settings.For(agency.JurisdictionId, agency.AgencyId);
                DateTime Before(string key) => now.AddDays(-own.EffectiveInt(key));

                var opened = Before(ConfigurationKeys.RecentRecordsDays);
                deleted += await db.RecentRecords.IgnoreQueryFilters()
                    .Where(r => r.JurisdictionId == agency.JurisdictionId && r.AgencyId == agency.AgencyId && r.LastAtUtc < opened)
                    .ExecuteDeleteAsync(cancellationToken);
                var happened = Before(ConfigurationKeys.WorkNoticeDays);
                deleted += await db.WorkNotices.IgnoreQueryFilters()
                    .Where(n => n.JurisdictionId == agency.JurisdictionId && n.AgencyId == agency.AgencyId && n.HappenedAtUtc < happened)
                    .ExecuteDeleteAsync(cancellationToken);
                var typed = Before(ConfigurationKeys.OwnToDoDays);
                var ticked = now - TickedOffFor;
                deleted += await db.OwnToDos.IgnoreQueryFilters()
                    .Where(t => t.JurisdictionId == agency.JurisdictionId && t.AgencyId == agency.AgencyId
                                && (t.CreatedAtUtc < typed || t.DoneAtUtc < ticked))
                    .ExecuteDeleteAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The cleanup of the users' own lists could not finish. It will try again at the next pass.");
        }

        if (deleted > 0)
            _logger.LogInformation("The users' own lists: {Rows} rows past their days were deleted.", deleted);
        return deleted;
    }
}
