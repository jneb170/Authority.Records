using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The rules about an account itself (roadmap 1.5), from the "Sign-in and sessions" settings of the account's primary
/// agency, <see cref="ApplicationUser.AgencyId"/>, never a member agency's (D8): a member agency's administrator must not be
/// able to loosen or tighten another agency's staff. An account in no agency (Super) gets the catalog's default.
/// </summary>
public interface IAccountRules
{
    /// <summary>The fewest characters a password of an account whose primary agency is <paramref name="agencyId"/> may have (D13).</summary>
    Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many days a password of an account whose primary agency is <paramref name="agencyId"/> may be used before a sign-in
    /// asks for a new one (D14, CJIS IA-5 f).
    /// </summary>
    Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default);
}

/// <summary>The catalog's defaults, for a host with no records database (the identity tests).</summary>
public sealed class DefaultAccountRules : IAccountRules
{
    public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConfigurationKeys.DefaultPasswordMinimumLength);

    public Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConfigurationKeys.DefaultPasswordMaxAgeDays);
}

/// <summary>
/// The agencies' stored values, read across every agency and kept for <see cref="CacheLifetime"/>, as
/// <see cref="AgencySessionLimits"/> keeps the session limits: a change applies to the next password set, or the next sign-in,
/// within a minute, without a records query on every check.
/// </summary>
public sealed class AgencyAccountRules(IServiceScopeFactory scopes, TimeProvider time) : IAccountRules
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private volatile Snapshot? _snapshot;

    private static readonly string[] Keys = [ConfigurationKeys.PasswordMinimumLength, ConfigurationKeys.PasswordMaxAgeDays];

    public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        ReadAsync(agencyId, ConfigurationKeys.PasswordMinimumLength, ConfigurationKeys.DefaultPasswordMinimumLength, cancellationToken);

    public Task<int> PasswordMaxAgeDaysAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        ReadAsync(agencyId, ConfigurationKeys.PasswordMaxAgeDays, ConfigurationKeys.DefaultPasswordMaxAgeDays, cancellationToken);

    private async Task<int> ReadAsync(Guid agencyId, string key, int noAgency, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return noAgency;
        var settings = await CurrentAsync(cancellationToken);
        // As the catalog resolves it: an agency that stores none, or one outside the setting's bounds, has the default.
        return settings.For(agencyId).EffectiveInt(key);
    }

    private async Task<AgencySettingsByAgency> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current.Settings;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every jurisdiction's agencies: an account signs in, or has its password set, before any request's tenant applies.
        var settings = await AgencySettings.ReadEveryAgencyAsync(
            db, Keys, anyJurisdiction: true, cancellationToken);
        _snapshot = new Snapshot(settings, now + CacheLifetime);
        return settings;
    }

    private sealed record Snapshot(AgencySettingsByAgency Settings, DateTimeOffset Until);
}
