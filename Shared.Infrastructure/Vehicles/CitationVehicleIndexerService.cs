using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Vehicles;

/// <summary>Settings for <see cref="CitationVehicleIndexerService"/>, section <c>CitationVehicleIndexer</c>.</summary>
public sealed class CitationVehicleIndexerOptions
{
    public const string SectionName = "CitationVehicleIndexer";

    public bool Enabled { get; init; } = true;

    /// <summary>Wait after startup before the first pass, so migrations, the demo seeder and the rebuild settle first.</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Time between passes (D16: every 15 minutes).</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// The citation vehicle indexer (roadmap 1.9, D16): on a timer, a pass of <see cref="CitationVehicleIndexer"/> over every
/// jurisdiction with issued citations. Its first pass is the backfill. System upkeep, not a user action: it writes as the
/// system (user <see cref="Guid.Empty"/>), and each change is audited through the outbox. Register it in one host only (the
/// UI host), so two processes never index at once. Its log carries ids and counts, never a plate (D21).
/// </summary>
public sealed class CitationVehicleIndexerService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _interval;
    private readonly CitationVehicleIndexerOptions _options;
    private readonly ILogger<CitationVehicleIndexerService> _logger;

    public CitationVehicleIndexerService(
        IServiceProvider services,
        IOptions<CitationVehicleIndexerOptions> options,
        ILogger<CitationVehicleIndexerService> logger)
    {
        _services = services;
        _options = options.Value;
        _logger = logger;

        var defaults = new CitationVehicleIndexerOptions();
        _initialDelay = HostedJobTime.InitialDelay(
            _options.InitialDelay, defaults.InitialDelay, $"{CitationVehicleIndexerOptions.SectionName}:InitialDelay", logger);
        _interval = HostedJobTime.Interval(_options.Interval, defaults.Interval, $"{CitationVehicleIndexerOptions.SectionName}:Interval", logger);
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

    /// <summary>One pass over every jurisdiction. A failure in one is logged and the others still run.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Guid> jurisdictionIds;
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            jurisdictionIds = await db.Citations
                .IgnoreQueryFilters()
                .Where(c => c.IsIssued && !c.IsDeleted)
                .Select(c => c.JurisdictionId)
                .Distinct()
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The citation vehicle indexer could not list jurisdictions. It will try again at the next interval.");
            return;
        }

        foreach (var jurisdictionId in jurisdictionIds)
        {
            try
            {
                using var scope = _services.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var pass = await CitationVehicleIndexer.RunAsync(db, jurisdictionId, cancellationToken);
                foreach (var failure in pass.Failures)
                    _logger.LogError(failure.Error, "The citation vehicle indexer could not index citation {CitationId}.", failure.CitationId);
                if (pass.Reached > 0)
                    _logger.LogInformation(
                        "Citation vehicle indexer, jurisdiction {JurisdictionId}: {Linked} linked ({VehiclesMade} vehicles made), {Ambiguous} for a person, "
                        + "{NotIndexable} with no plate, {Failed} failed, {Off} off, {Skipped} skipped, {VehiclesRetired} vehicles retired.",
                        jurisdictionId, pass.Linked, pass.VehiclesMade, pass.Ambiguous, pass.NotIndexable, pass.Failed, pass.Off,
                        pass.Skipped, pass.VehiclesRetired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "The citation vehicle indexer failed for jurisdiction {JurisdictionId}.", jurisdictionId);
            }
        }
    }
}
