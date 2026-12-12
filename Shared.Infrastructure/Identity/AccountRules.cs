using Microsoft.EntityFrameworkCore;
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
        var snapshot = await CurrentAsync(cancellationToken);
        return snapshot.PasswordMinimumLength.GetValueOrDefault(agencyId, ConfigurationKeys.DefaultPasswordMinimumLength);
    }

    private async Task<Snapshot> CurrentAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (_snapshot is { } current && current.Until > now)
            return current;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Every agency's row (no request's tenant applies), the deleted ones left out so a reset falls back to the default.
        var rows = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Key == ConfigurationKeys.PasswordMinimumLength && !c.IsDeleted)
            .Select(c => new { c.AgencyId, c.Key, c.Value })
            .ToListAsync(cancellationToken);

        var minimum = new Dictionary<Guid, int>();
        foreach (var row in rows)
            // Resolved as the catalog resolves it: a value outside the setting's bounds is not used, the default is.
            minimum[row.AgencyId] = AgencySettings.From([new StoredSetting(row.Key, row.Value, null)]).EffectiveInt(row.Key);

        var snapshot = new Snapshot(minimum, now + CacheLifetime);
        _snapshot = snapshot;
        return snapshot;
    }

    private sealed record Snapshot(IReadOnlyDictionary<Guid, int> PasswordMinimumLength, DateTimeOffset Until);
}
