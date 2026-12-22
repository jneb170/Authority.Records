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
        var settings = await CurrentAsync(cancellationToken);
        return TimeSpan.FromHours(Strictest(settings, ConfigurationKeys.SessionAbsoluteLimitHours, agencyIds, ConfigurationKeys.DefaultSessionAbsoluteLimitHours));
    }

    public async Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<Guid> agencyIds, CancellationToken cancellationToken = default)
    {
        var settings = await CurrentAsync(cancellationToken);
        return TimeSpan.FromMinutes(Strictest(settings, ConfigurationKeys.SessionIdleLockMinutes, agencyIds, ConfigurationKeys.DefaultSessionIdleLockMinutes));
    }

    /// <summary>
    /// The smallest value among <paramref name="agencyIds"/> (D8): each agency's as the catalog resolves it, so an agency that
    /// stores none, or one outside the setting's bounds, counts with the default. An account in no agency gets
    /// <paramref name="fallback"/>.
    /// </summary>
    private static int Strictest(AgencySettingsByAgency settings, string key, IReadOnlyCollection<Guid> agencyIds, int fallback) =>
        agencyIds.Count == 0 ? fallback : agencyIds.Min(a => settings.For(a).EffectiveInt(key));

    private async Task<AgencySettingsByAgency> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current.Settings;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every jurisdiction's agencies: the sign-in and the session check run before any request's tenant applies.
        var settings = await AgencySettings.ReadEveryAgencyAsync(
            db, [ConfigurationKeys.SessionAbsoluteLimitHours, ConfigurationKeys.SessionIdleLockMinutes], anyJurisdiction: true, cancellationToken);
        _snapshot = new Snapshot(settings, now + CacheLifetime);
        return settings;
    }

    private sealed record Snapshot(AgencySettingsByAgency Settings, DateTimeOffset Until);
}
