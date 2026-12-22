using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The rules about an account itself (roadmap 1.5), from the "Sign-in and sessions" settings of the account's primary
/// agency, <see cref="ApplicationUser.AgencyId"/>, never a member agency's (D8): a member agency's administrator must not be
/// able to loosen or tighten another agency's staff. An account in no agency (Super) gets the catalog's default. PR 6b adds
/// the maximum password age.
/// </summary>
public interface IAccountRules
{
    /// <summary>The fewest characters a password of an account whose primary agency is <paramref name="agencyId"/> may have (D13).</summary>
    Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default);
}

/// <summary>The catalog's defaults, for a host with no records database (the identity tests).</summary>
public sealed class DefaultAccountRules : IAccountRules
{
    public Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConfigurationKeys.DefaultPasswordMinimumLength);
}

/// <summary>
/// The agencies' stored values, read across every agency and kept for <see cref="CacheLifetime"/>, as
/// <see cref="AgencySessionLimits"/> keeps the session limits: a change applies to the next password set within a minute,
/// without a records query on every check.
/// </summary>
public sealed class AgencyAccountRules(IServiceScopeFactory scopes, TimeProvider time) : IAccountRules
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private volatile Snapshot? _snapshot;

    public async Task<int> PasswordMinimumLengthAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty)
            return ConfigurationKeys.DefaultPasswordMinimumLength;
        var settings = await CurrentAsync(cancellationToken);
        // As the catalog resolves it: an agency that stores none, or one outside the setting's bounds, has the default.
        return settings.For(agencyId).EffectiveInt(ConfigurationKeys.PasswordMinimumLength);
    }

    private async Task<AgencySettingsByAgency> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current.Settings;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every jurisdiction's agencies: an account's password can be set before any request's tenant applies.
        var settings = await AgencySettings.ReadEveryAgencyAsync(
            db, [ConfigurationKeys.PasswordMinimumLength], anyJurisdiction: true, cancellationToken);
        _snapshot = new Snapshot(settings, now + CacheLifetime);
        return settings;
    }

    private sealed record Snapshot(AgencySettingsByAgency Settings, DateTimeOffset Until);
}
