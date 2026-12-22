using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Hotkeys;

/// <summary>
/// The four shortcuts as settings of a region and an agency (roadmap 3.11, D12 and D15), and what choosing one for either
/// must keep to: the region's lock, and that no two actions share their keys.
/// </summary>
internal static class AgencyShortcuts
{
    /// <summary>Each action and the setting that holds its keys.</summary>
    public static IReadOnlyList<(string Action, SettingDefinition Setting)> All { get; } =
    [
        (HotkeyActions.New, SettingsCatalog.Get(ConfigurationKeys.HotkeyNew)),
        (HotkeyActions.Modify, SettingsCatalog.Get(ConfigurationKeys.HotkeyModify)),
        (HotkeyActions.Save, SettingsCatalog.Get(ConfigurationKeys.HotkeySave)),
        (HotkeyActions.Release, SettingsCatalog.Get(ConfigurationKeys.HotkeyRelease)),
    ];

    /// <summary>Why the agency may not have <paramref name="keys"/> for one shortcut, its others left as they are; null when it may.</summary>
    public static string? Refusal(AgencySettings settings, SettingDefinition definition, string keys)
    {
        var mine = MySettings.Over(settings);
        if (mine.IsLocked(definition))
            return SettingWrites.LockRefusal(definition, mine.Inherited(definition).Value);
        return Shared(definition.Key, keys, key => mine.Effective(key)!);
    }

    /// <summary>
    /// Why the agency may not go back to what one shortcut inherits: another of its shortcuts has those keys. Null when it may,
    /// or when nothing changes, since the region's lock already keeps the agency's own out of use.
    /// </summary>
    public static string? ResetRefusal(AgencySettings settings, SettingDefinition definition)
    {
        var mine = MySettings.Over(settings);
        return settings.Row(definition) is null || mine.IsLocked(definition)
            ? null
            : Shared(definition.Key, mine.Inherited(definition).Value!, key => mine.Effective(key)!);
    }

    /// <summary>
    /// Why the setting <paramref name="key"/> may not take <paramref name="keys"/>: another action already has them
    /// (<paramref name="inUse"/> answers each other setting's keys). Null when none does.
    /// </summary>
    public static string? Shared(string key, string keys, Func<string, string> inUse) =>
        All.FirstOrDefault(s => s.Setting.Key != key && HotkeyRules.Same(keys, inUse(s.Setting.Key))) is { Action: { } action }
            ? $"{keys} is already used for {HotkeyRules.Label(action)}. Choose another shortcut."
            : null;
}
