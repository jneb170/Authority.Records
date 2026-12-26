using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// How long a session may last, stay idle before it locks, and make administrator changes on one password check (roadmap 1.5): the strictest value among the agencies its
/// account belongs to (D8), from the "Sign-in and sessions" settings. An agency's value is its own where its region lets it
/// be, or its region's (roadmap 3.11, D8); an account of a region that belongs to no agency gets the region's. An account in
/// neither (Super) gets the catalog's default.
/// </summary>
public interface ISessionLimits
{
    /// <summary>How long after its full sign-in a session of an account in <paramref name="agencies"/> ends (D6).</summary>
    Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default);

    /// <summary>How long without activity a session of an account in <paramref name="agencies"/> stays unlocked (PR 3a, D5).</summary>
    Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default);

    /// <summary>
    /// How recently somebody in <paramref name="agencies"/> must have given their password for a privileged function (PR 7b, D19);
    /// zero asks for it each time.
    /// </summary>
    Task<TimeSpan> PrivilegedWindowAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default);
}

/// <summary>The catalog's defaults, for a host with no records database (the identity tests).</summary>
public sealed class DefaultSessionLimits : ISessionLimits
{
    public static readonly TimeSpan AbsoluteLimit = TimeSpan.FromHours(ConfigurationKeys.DefaultSessionAbsoluteLimitHours);

    public static readonly TimeSpan IdleLock = TimeSpan.FromMinutes(ConfigurationKeys.DefaultSessionIdleLockMinutes);

    public Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
        Task.FromResult(AbsoluteLimit);

    public static readonly TimeSpan PrivilegedWindow = TimeSpan.FromMinutes(ConfigurationKeys.DefaultPrivilegedReauthenticationMinutes);

    public Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
        Task.FromResult(IdleLock);

    public Task<TimeSpan> PrivilegedWindowAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default) =>
        Task.FromResult(PrivilegedWindow);
}

/// <summary>
/// The agencies' and the regions' stored values, read across every one and kept for <see cref="CacheLifetime"/>, so a change reaches
/// open sessions at their next check, within a minute (D8), without a records query on every request.
/// </summary>
public sealed class AgencySessionLimits(IServiceScopeFactory scopes, TimeProvider time) : ISessionLimits
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private volatile Snapshot? _snapshot;

    public async Task<TimeSpan> AbsoluteLimitAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default)
    {
        var settings = await CurrentAsync(cancellationToken);
        return TimeSpan.FromHours(Strictest(settings, ConfigurationKeys.SessionAbsoluteLimitHours, agencies, ConfigurationKeys.DefaultSessionAbsoluteLimitHours));
    }

    public async Task<TimeSpan> IdleLockAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default)
    {
        var settings = await CurrentAsync(cancellationToken);
        return TimeSpan.FromMinutes(Strictest(settings, ConfigurationKeys.SessionIdleLockMinutes, agencies, ConfigurationKeys.DefaultSessionIdleLockMinutes));
    }

    public async Task<TimeSpan> PrivilegedWindowAsync(IReadOnlyCollection<AgencyInRegion> agencies, CancellationToken cancellationToken = default)
    {
        var settings = await CurrentAsync(cancellationToken);
        return TimeSpan.FromMinutes(Strictest(
            settings, ConfigurationKeys.PrivilegedReauthenticationMinutes, agencies, ConfigurationKeys.DefaultPrivilegedReauthenticationMinutes));
    }

    /// <summary>
    /// The smallest value among <paramref name="agencies"/> (D8): each agency's as the catalog resolves it, so an agency that
    /// stores none, or one outside the setting's bounds, counts with its region's, or the default. An account in no agency and
    /// no region gets <paramref name="fallback"/>.
    /// </summary>
    private static int Strictest(AgencySettingsByAgency settings, string key, IReadOnlyCollection<AgencyInRegion> agencies, int fallback) =>
        agencies.Count == 0 ? fallback : agencies.Min(a => settings.For(a.JurisdictionId, a.AgencyId).EffectiveInt(key));

    private async Task<AgencySettingsByAgency> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current.Settings;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every jurisdiction's agencies: the sign-in and the session check run before any request's tenant applies.
        var settings = await AgencySettings.ReadEveryAgencyAsync(
            db, [ConfigurationKeys.SessionAbsoluteLimitHours, ConfigurationKeys.SessionIdleLockMinutes, ConfigurationKeys.PrivilegedReauthenticationMinutes],
            anyJurisdiction: true, cancellationToken);
        _snapshot = new Snapshot(settings, now + CacheLifetime);
        return settings;
    }

    private sealed record Snapshot(AgencySettingsByAgency Settings, DateTimeOffset Until);
}
