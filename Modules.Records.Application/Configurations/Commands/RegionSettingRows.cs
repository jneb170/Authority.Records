using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Region;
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
    private readonly IReadOnlyCollection<string> _keys;
    private readonly Dictionary<string, JurisdictionSetting> _rows;

    private RegionSettingRows(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<string> keys, Dictionary<string, JurisdictionSetting> rows)
    {
        _db = db;
        _jurisdictionId = jurisdictionId;
        _keys = keys;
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
        return new RegionSettingRows(db, jurisdictionId, keys, rows.ToDictionary(r => r.Key, StringComparer.Ordinal));
    }

    /// <summary>The region's stored value and lock, or null when it has none.</summary>
    public RegionSetting? Current(string key) =>
        _rows.GetValueOrDefault(key) is { IsDeleted: false } row ? new RegionSetting(key, row.Value, row.Locked) : null;

    /// <summary>Whether the region has, or once had, a value of the setting: one it took away counts.</summary>
    public bool EverHeld(string key) => _rows.ContainsKey(key);

    /// <summary>The id of the setting's row, for its change row. A setting that changed has one, a reset one included.</summary>
    internal Guid IdOf(string key) => _rows[key].Id;

    /// <summary>
    /// Stores the region's value as given, or takes it away, lock and all, where it is null, blank or the product's default: a
    /// region holds only what differs (D36), so it follows the default again. The default is kept where it is locked, since
    /// the lock is what differs.
    /// </summary>
    public void Set(string key, string? value, bool locked, Guid userId)
    {
        var row = _rows.GetValueOrDefault(key);
        if (string.IsNullOrWhiteSpace(value) || (!locked && IsDefault(key, value)))
            row?.SoftDelete(userId);
        else if (row is not null)
            row.SetValue(value, locked, userId);
        else
            _db.JurisdictionSettings.Add(_rows[key] = new JurisdictionSetting(_jurisdictionId, key, value, locked));
    }

    /// <summary>
    /// Saves everything the command changed. Two administrators of the region, who can be in different agencies, may save the
    /// same value at the same moment: the second then meets the first's new row or its new version. Nothing of the second is
    /// kept, and the person is told why in words, not in the database's. Any other failure stays what it is.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DbUpdateConcurrencyException(ChangedMeanwhile, ex);
        }
        catch (DbUpdateException ex)
        {
            if (!await AddedMeanwhileAsync(cancellationToken))
                throw;
            throw new DbUpdateConcurrencyException(ChangedMeanwhile, ex);
        }
    }

    /// <summary>Whether the region now has a row of one of these settings, or of its old columns, that was not there when they were read.</summary>
    private async Task<bool> AddedMeanwhileAsync(CancellationToken cancellationToken)
    {
        var ours = _rows.Values.Select(r => r.Id).ToList();
        return await RegionSettingColumns.AddedMeanwhileAsync(_db, _jurisdictionId, cancellationToken)
               || await _db.JurisdictionSettings.AsNoTracking()
                   .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.SoftDelete])
                   .AnyAsync(s => s.JurisdictionId == _jurisdictionId && _keys.Contains(s.Key) && !ours.Contains(s.Id), cancellationToken);
    }

    /// <summary>Whether the value is the product's own default, written the same way.</summary>
    private static bool IsDefault(string key, string? value) =>
        value is not null && string.Equals(value, SettingsCatalog.Get(key).Default(StateProfile.Unknown), StringComparison.Ordinal);
}
