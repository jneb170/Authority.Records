using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Names;

/// <summary>Settings for <see cref="NameDuplicateScanService"/>, section <c>NameDuplicateScan</c>.</summary>
public sealed class NameDuplicateScanOptions
{
    public const string SectionName = "NameDuplicateScan";

    public bool Enabled { get; init; } = true;

    /// <summary>Wait after startup before the first scan, so migrations and the rebuild settle first.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Time between scans. Each scan only looks at names changed since the previous one.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// The background duplicate job for the Master Name Index (LEITSC section 2): on a timer, it
/// runs the duplicate scan for every jurisdiction that has names, feeding the possible
/// duplicate queue. It is system upkeep, not a user action, so it runs the handler directly
/// rather than sending the reviewer-only command, as the automatic read-model rebuild does.
/// Register it in one host only (the UI host), so two processes never scan at once.
/// </summary>
public sealed class NameDuplicateScanService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _interval;
    private readonly NameDuplicateScanOptions _options;
    private readonly ILogger<NameDuplicateScanService> _logger;

    public NameDuplicateScanService(
        IServiceProvider services,
        IOptions<NameDuplicateScanOptions> options,
        ILogger<NameDuplicateScanService> logger)
    {
        _services = services;
        _options = options.Value;
        _logger = logger;

        var defaults = new NameDuplicateScanOptions();
        _initialDelay = HostedJobTime.InitialDelay(
            _options.InitialDelay, defaults.InitialDelay, $"{NameDuplicateScanOptions.SectionName}:InitialDelay", logger);
        _interval = HostedJobTime.Interval(_options.Interval, defaults.Interval, $"{NameDuplicateScanOptions.SectionName}:Interval", logger);
    }

    /// <summary>The times in use: the settings', or the default for one out of its range (<see cref="HostedJobTime"/>).</summary>
    internal (TimeSpan InitialDelay, TimeSpan Interval) Times => (_initialDelay, _interval);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        try
        {
            await Task.Delay(_initialDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(_interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One scan of every jurisdiction. A failure in one is logged and the others still run.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Guid> jurisdictionIds;
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            jurisdictionIds = await db.Names
                .IgnoreQueryFilters()
                .Select(n => n.JurisdictionId)
                .Distinct()
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The name duplicate scan could not list jurisdictions. It will try again at the next interval.");
            return;
        }

        foreach (var jurisdictionId in jurisdictionIds)
        {
            try
            {
                using var scope = _services.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);

                var handler = ActivatorUtilities.CreateInstance<ScanNameDuplicatesHandler>(scope.ServiceProvider);
                var result = await handler.Handle(new ScanNameDuplicatesCommand(), cancellationToken);

                if (result.AlreadyRunning)
                    _logger.LogInformation("Name duplicate scan skipped for jurisdiction {JurisdictionId}: another scan is running.", jurisdictionId);
                else
                    _logger.LogInformation(
                        "Name duplicate scan for jurisdiction {JurisdictionId}: {NamesScanned} names scanned, {PairsFound} pairs found, {PairsClosed} closed.",
                        jurisdictionId, result.NamesScanned, result.PairsFound, result.PairsClosed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Name duplicate scan failed for jurisdiction {JurisdictionId}.", jurisdictionId);
            }
        }
    }
}
