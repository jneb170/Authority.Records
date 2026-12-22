using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Region;

/// <summary>
/// The old columns of the region's values, written in the same save as their rows until PR 4b drops them (roadmap 3.11, D14),
/// so that an image from before PR 4a, which reads the columns, still sees the value in use. Nothing reads them here.
/// </summary>
internal static class RegionSettingColumns
{
    /// <param name="value">The region's value after the change; null when it has none.</param>
    public static async Task WriteAsync(
        IApplicationDbContext db, Guid jurisdictionId, string key, string? value, CancellationToken cancellationToken)
    {
        Action<JurisdictionConfiguration>? write = key switch
        {
            ConfigurationKeys.HotkeyNew => c => c.UpdateHotkeys(value, c.HotkeyModify, c.HotkeySave, c.HotkeyRelease),
            ConfigurationKeys.HotkeyModify => c => c.UpdateHotkeys(c.HotkeyNew, value, c.HotkeySave, c.HotkeyRelease),
            ConfigurationKeys.HotkeySave => c => c.UpdateHotkeys(c.HotkeyNew, c.HotkeyModify, value, c.HotkeyRelease),
            ConfigurationKeys.HotkeyRelease => c => c.UpdateHotkeys(c.HotkeyNew, c.HotkeyModify, c.HotkeySave, value),
            ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier => c => c.SetNameAutoLinking(value == AttachmentSettingValues.On),
            ConfigurationKeys.MustCloseAllArrests => c => c.SetMustCloseAllArrests(value == AttachmentSettingValues.On),
            _ => null,
        };
        if (write is null)
            return;

        var config = await db.JurisdictionConfigurations.FirstOrDefaultAsync(c => c.JurisdictionId == jurisdictionId, cancellationToken);
        if (config is null)
        {
            // No columns yet and nothing to say in them: every column's empty value is the default.
            if (value is null)
                return;
            config = new JurisdictionConfiguration(jurisdictionId, false, false);
            db.JurisdictionConfigurations.Add(config);
        }
        write(config);
    }

    /// <summary>
    /// After a failed save that wrote the columns: whether another save gave the region its one row of them first, as two first
    /// values of two settings saved at the same moment do.
    /// </summary>
    public static async Task<bool> AddedMeanwhileAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var ours = db.JurisdictionConfigurations.Local.Where(c => c.JurisdictionId == jurisdictionId).Select(c => c.Id).ToList();
        return ours.Count > 0
               && await db.JurisdictionConfigurations.AsNoTracking()
                   .AnyAsync(c => c.JurisdictionId == jurisdictionId && !ours.Contains(c.Id), cancellationToken);
    }
}
