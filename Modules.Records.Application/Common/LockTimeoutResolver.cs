using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// Reads an agency's configured record-lock timeout through <see cref="AgencySettings"/>, which falls back to
/// <see cref="ConfigurationKeys.DefaultLockTimeoutSeconds"/> when unset.
/// Used by the lock-acquisition handlers so the timeout passed to
/// <c>AcquireLock</c> reflects the record's owning agency.
/// </summary>
public static class LockTimeoutResolver
{
    public static async Task<TimeSpan> ResolveAsync(
        IApplicationDbContext db,
        Guid agencyId,
        CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return LockTimeout.FromConfigValue(settings.Effective(ConfigurationKeys.LockTimeoutSeconds));
    }

    /// <summary>
    /// Resolves a lock timeout from another setting of the catalog, whose own default is used when it is unset;
    /// <paramref name="defaultSeconds"/> is for a setting that gives no positive number of seconds.
    /// Used for Narratives, which deliberately use a much longer timeout
    /// (<see cref="ConfigurationKeys.NarrativeLockTimeoutSeconds"/>) than ordinary records.
    /// </summary>
    public static async Task<TimeSpan> ResolveAsync(
        IApplicationDbContext db,
        Guid agencyId,
        string configKey,
        int defaultSeconds,
        CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return int.TryParse(settings.Effective(configKey), out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(defaultSeconds);
    }
}
