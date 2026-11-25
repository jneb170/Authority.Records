using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Logs <see cref="RecordTimeZone.UnknownStoredZone"/>: a record whose stored zone this host does not know is read in
/// its agency's zone instead (#134). The domain cannot log, so this host service listens while the host runs.
/// </summary>
public sealed class RecordTimeZoneLogging : IHostedService
{
    private readonly ILogger<RecordTimeZoneLogging> _logger;

    public RecordTimeZoneLogging(ILogger<RecordTimeZoneLogging> logger) => _logger = logger;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        RecordTimeZone.UnknownStoredZone += OnUnknownStoredZone;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        RecordTimeZone.UnknownStoredZone -= OnUnknownStoredZone;
        return Task.CompletedTask;
    }

    internal void OnUnknownStoredZone(string storedId, string usedId) =>
        _logger.LogWarning(
            "A record's stored time zone {StoredZone} is not known on this host; its times were read in {UsedZone}, " +
            "the agency's zone, instead. Check the host's time-zone data.",
            storedId, usedId);
}
