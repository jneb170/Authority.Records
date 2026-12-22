using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Commands;

/// <summary>
/// One region's rows of the settings a command writes (roadmap 3.11, D11), reset (soft-deleted) ones included, since the
/// unique index still holds them: the one place a region's row is written, for its commands and for the start-up step that
/// copied the old columns. A command saves through <see cref="SaveAsync"/>, its change row in the same save; the step
/// saves with its own mark.
/// </summary>
public sealed class RegionSettingRows
{
    internal const string ChangedMeanwhile = "Someone else changed these settings at the same time. Reload the page and try again.";

    private readonly IApplicationDbContext _db;
    private readonly Guid _jurisdictionId;
    private readonly Dictionary<string, JurisdictionSetting> _rows;

    private RegionSettingRows(IApplicationDbContext db, Guid jurisdictionId, Dictionary<string, JurisdictionSetting> rows)
    {
        _db = db;
        _jurisdictionId = jurisdictionId;
        _rows = rows;
    }

    /// <summary>
    /// The rows of <paramref name="keys"/> of the named jurisdiction, which need not be the signed-in user's: the start-up
    /// step has none.
    /// </summary>
    public static async Task<RegionSettingRows> LoadAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
            if (!SettingsCatalog.Get(key).Layers.HasFlag(SettingLayers.Region))
                throw new InvalidOperationException($"\"{key}\" is not a setting a region may hold (roadmap 3.11, D4).");

        var rows = await db.JurisdictionSettings
            .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.SoftDelete])
            .Where(s => s.JurisdictionId == jurisdictionId && keys.Contains(s.Key))
            .ToListAsync(cancellationToken);
        return new RegionSettingRows(db, jurisdictionId, rows.ToDictionary(r => r.Key, StringComparer.Ordinal));
    }

    /// <summary>The region's stored value, or null when it has none.</summary>
    public string? Value(string key) => _rows.GetValueOrDefault(key) is { IsDeleted: false } row ? row.Value : null;

    /// <summary>
    /// Stores the region's value as given, or takes it away where it is null, blank or the product's default: a region holds
    /// only what differs (D36), so it follows the default again.
    /// </summary>
    public void Set(string key, string? value, Guid userId)
    {
        var row = _rows.GetValueOrDefault(key);
        if (string.IsNullOrWhiteSpace(value) || IsDefault(key, value))
            row?.SoftDelete(userId);
        else if (row is not null)
            row.SetValue(value, userId);
        else
            _db.JurisdictionSettings.Add(_rows[key] = new JurisdictionSetting(_jurisdictionId, key, value));
    }

    /// <summary>
    /// Saves everything the command changed. Two administrators of the region, who can be in different agencies, may save at
    /// the same moment: the second then meets the first's new row or its new version. Nothing of the second is kept, and the
    /// person is told why in words, not in the database's.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.Entries.Any(e => e.Entity is JurisdictionSetting or JurisdictionConfiguration))
        {
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
    }

    /// <summary>Whether the value is the product's own default, written the same way.</summary>
    public static bool IsDefault(string key, string? value) =>
        value is not null && string.Equals(value, SettingsCatalog.Get(key).Default(StateProfile.Unknown), StringComparison.Ordinal);
}
