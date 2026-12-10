using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// How long a session may last, and stay idle before it locks (roadmap 1.5): the strictest value among the agencies its
/// account belongs to (D8), from the "Sign-in and sessions" settings. An account in no agency (Super) gets the catalog's
/// default.
/// </summary>
public interface ISessionLimits
{
    /// <summary>How long after its full sign-in a session of an account in <paramref name="agencyIds"/> ends (D6).</summary>
    Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default);

    /// <summary>How long without activity a session of an account in <paramref name="agencyIds"/> stays unlocked (PR 3a, D5).</summary>
    Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default);
}

/// <summary>The catalog's defaults, for a host with no records database (the identity tests).</summary>
public sealed class DefaultSessionLimits : ISessionLimits
{
    public static readonly TimeSpan AbsoluteLimit = TimeSpan.FromHours(ConfigurationKeys.DefaultSessionAbsoluteLimitHours);

    public static readonly TimeSpan IdleLock = TimeSpan.FromMinutes(ConfigurationKeys.DefaultSessionIdleLockMinutes);

    public Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(AbsoluteLimit);

    public Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(IdleLock);
}

/// <summary>
/// The agencies' stored values, read across every agency and kept for <see cref="CacheLifetime"/>, so a change reaches
/// open sessions at their next check, within a minute (D8), without a records query on every request.
/// </summary>
public sealed class AgencySessionLimits(IServiceScopeFactory scopes, TimeProvider time) : ISessionLimits
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private volatile Snapshot? _snapshot;

    public async Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default)
    {
        var snapshot = await CurrentAsync(cancellationToken);
        return TimeSpan.FromHours(Strictest(snapshot.AbsoluteLimitHours, agencyIds, ConfigurationKeys.DefaultSessionAbsoluteLimitHours));
    }

    public async Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default)
    {
        var snapshot = await CurrentAsync(cancellationToken);
        return TimeSpan.FromMinutes(Strictest(snapshot.IdleLockMinutes, agencyIds, ConfigurationKeys.DefaultSessionIdleLockMinutes));
    }

    /// <summary>The smallest value among <paramref name="agencyIds"/>, each agency without one taking the default (D8).</summary>
    private static int Strictest(IReadOnlyDictionary<Guid, int> values, IReadOnlyCollection<Guid> agencyIds, int fallback) =>
        agencyIds.Count == 0 ? fallback : agencyIds.Min(a => values.GetValueOrDefault(a, fallback));

    private async Task<Snapshot> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every agency's row (no request's tenant applies), the deleted ones left out so a reset falls back to the default.
        var rows = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => (c.Key == ConfigurationKeys.SessionAbsoluteLimitHours || c.Key == ConfigurationKeys.SessionIdleLockMinutes)
                && !c.IsDeleted)
            .Select(c => new { c.AgencyId, c.Key, c.Value })
            .ToListAsync(cancellationToken);

        var absolute = new Dictionary<Guid, int>();
        var idle = new Dictionary<Guid, int>();
        foreach (var row in rows)
        {
            // Resolved as the catalog resolves it: a value outside the setting's bounds is not used, the default is.
            var settings = AgencySettings.From([new StoredSetting(row.Key, row.Value, null)]);
            (row.Key == ConfigurationKeys.SessionAbsoluteLimitHours ? absolute : idle)[row.AgencyId] = settings.EffectiveInt(row.Key);
        }

        var snapshot = new Snapshot(absolute, idle, now + CacheLifetime);
        _snapshot = snapshot;
        return snapshot;
    }

    private sealed record Snapshot(
        IReadOnlyDictionary<Guid, int> AbsoluteLimitHours, IReadOnlyDictionary<Guid, int> IdleLockMinutes, DateTimeOffset Until);
}
