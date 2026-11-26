using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// An agency's settings, read in one query and resolved through <see cref="SettingsCatalog"/> (roadmap 1.26). New code
/// reads settings through this, rather than querying <see cref="IApplicationDbContext.AgencyConfigurations"/> and
/// parsing a value with its own fallback.
/// </summary>
public sealed class AgencySettings
{
    private readonly IReadOnlyDictionary<string, StoredSetting> _stored;

    private AgencySettings(IReadOnlyDictionary<string, StoredSetting> stored)
    {
        _stored = stored;
        State = StateProfile.FromConfigValue(StoredValue(ConfigurationKeys.AgencyState));
    }

    /// <summary>The agency's state, which some defaults and legal floors follow.</summary>
    public StateProfile State { get; }

    /// <summary>Every stored row, the keys the catalog does not declare included.</summary>
    public IEnumerable<StoredSetting> Stored => _stored.Values;

    public static async Task<AgencySettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var rows = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId)
            .Select(c => new StoredSetting(c.Key, c.Value, c.ModifiedAt ?? c.CreatedAt))
            .ToListAsync(cancellationToken);
        return From(rows);
    }

    /// <summary>For tests and callers that already hold the rows.</summary>
    public static AgencySettings From(IEnumerable<StoredSetting> rows) =>
        new(rows.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));

    /// <summary>The agency's stored value of a declared setting, or null when unset.</summary>
    public string? StoredValue(string key)
    {
        SettingsCatalog.Get(key);
        return _stored.TryGetValue(key, out var row) ? row.Value : null;
    }

    /// <summary>The value the application uses: the stored value as its reader takes it, otherwise the default.</summary>
    public string? Effective(string key) => SettingsCatalog.Get(key).Resolve(StoredValue(key), State);

    /// <summary><see cref="Effective"/> as a whole number, for a <see cref="SettingKind.WholeNumber"/> setting.</summary>
    public int EffectiveInt(string key) =>
        int.TryParse(Effective(key), out var value)
            ? value
            : throw new InvalidOperationException($"{key} does not resolve to a whole number.");

    internal DateTime? ChangedAt(string key) => _stored.TryGetValue(key, out var row) ? row.ChangedAtUtc : null;
}

/// <summary>One stored setting row.</summary>
public sealed record StoredSetting(string Key, string Value, DateTime? ChangedAtUtc);
