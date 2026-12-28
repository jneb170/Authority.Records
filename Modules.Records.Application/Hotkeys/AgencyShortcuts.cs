using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Hotkeys;

/// <summary>
/// The four shortcuts as settings of a region, an agency and a person (roadmap 3.11, D12, D15 and D25), and what choosing one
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

    /// <summary>
    /// Why the agency may not have <paramref name="keys"/> for one shortcut, its others left as they are; null when it may. Keys its
    /// people press for it already are not judged again, so a lock is placed or lifted also where the region has since given another
    /// action the same ones.
    /// </summary>
    public static string? Refusal(AgencySettings settings, SettingDefinition definition, string keys)
    {
        var mine = MySettings.Over(settings);
        if (mine.IsLocked(definition))
            return SettingWrites.LockRefusal(definition, mine.Inherited(definition).Value);
        return HotkeyRules.Same(keys, mine.Effective(definition.Key)!) ? null : Shared(definition.Key, keys, key => mine.Effective(key)!);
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
    /// Several shortcuts changed together, as an import does: those left out, each with why, because another action would have
    /// the same keys once the rest are made. A shortcut the region locked is not judged: its new keys would not be in use. Nor is one
    /// whose keys stay the ones in use, its lock alone changing.
    /// </summary>
    /// <param name="changes">The new keys by setting; null to go back to what the agency inherits.</param>
    public static IReadOnlyDictionary<string, string> Clashes(AgencySettings settings, IReadOnlyDictionary<string, string?> changes)
    {
        var mine = MySettings.Over(settings);
        var made = All.Select(s => s.Setting).Where(s => changes.ContainsKey(s.Key) && !mine.IsLocked(s))
            .ToDictionary(s => s.Key, s => changes[s.Key] ?? mine.Inherited(s).Value!, StringComparer.Ordinal)
            .Where(c => !HotkeyRules.Same(c.Value, mine.Effective(c.Key)!)).ToDictionary(StringComparer.Ordinal);
        return LeftOut(made, key => mine.Effective(key)!).ToDictionary(c => c.Key, c => AlreadyUsed(c.Value.Keys, c.Value.By), StringComparer.Ordinal);
    }

    /// <summary>
    /// A person's own shortcuts that are not used in the agency they are working in, each with the setting of the action that has
    /// its keys there (D25). Theirs is one for every agency, so keys free in one can be taken in another; the agency's stand,
    /// because its other people and its training use them. A locked one is not judged: the lock keeps it out already.
    /// </summary>
    public static IReadOnlyDictionary<string, SettingDefinition> OwnKeysTaken(MySettings mine)
    {
        var own = All.Select(s => s.Setting).Where(s => mine.LockedBy(s) is null && mine.Own(s) is not null)
            .ToDictionary(s => s.Key, s => mine.Own(s)!, StringComparer.Ordinal);
        return LeftOut(own, key => mine.WithoutOwn(SettingsCatalog.Get(key)).Value!)
            .ToDictionary(c => c.Key, c => c.Value.By, StringComparer.Ordinal);
    }

    /// <summary>
    /// Those of <paramref name="chosen"/> (keys by setting) that give way because another action has the same keys, with that
    /// action's setting. One at a time: a shortcut left out goes back to <paramref name="otherwise"/>, keys another of the chosen may have.
    /// </summary>
    private static Dictionary<string, (string Keys, SettingDefinition By)> LeftOut(Dictionary<string, string> chosen, Func<string, string> otherwise)
    {
        var standing = new Dictionary<string, string>(chosen, StringComparer.Ordinal);
        var leftOut = new Dictionary<string, (string Keys, SettingDefinition By)>(StringComparer.Ordinal);
        while (standing.Select(c => (c.Key, Keys: c.Value, By: HeldBy(c.Key, c.Value, InUse))).FirstOrDefault(c => c.By is not null) is { By: { } by } clash)
        {
            standing.Remove(clash.Key);
            leftOut[clash.Key] = (clash.Keys, by);
        }
        // Who has the keys once all have given way: the one each gave way to may have given way itself.
        return leftOut.ToDictionary(c => c.Key, c => (c.Value.Keys, HeldBy(c.Key, c.Value.Keys, InUse) ?? c.Value.By), StringComparer.Ordinal);

        string InUse(string key) => standing.TryGetValue(key, out var keys) ? keys : otherwise(key);
    }

    /// <summary>
    /// Why the setting <paramref name="key"/> may not take <paramref name="keys"/>: another action already has them
    /// (<paramref name="inUse"/> answers each other setting's keys). Null when none does.
    /// </summary>
    public static string? Shared(string key, string keys, Func<string, string> inUse) =>
        HeldBy(key, keys, inUse) is { } by ? AlreadyUsed(keys, by) : null;

    /// <summary>The setting of another action that has <paramref name="keys"/>, or null.</summary>
    public static SettingDefinition? HeldBy(string key, string keys, Func<string, string> inUse) =>
        All.FirstOrDefault(s => s.Setting.Key != key && HotkeyRules.Same(keys, inUse(s.Setting.Key))).Setting;

    public static string AlreadyUsed(string keys, SettingDefinition by) => $"{keys} is already used for {Label(by)}. Choose another shortcut.";

    /// <summary>What the action of a shortcut's setting goes by: New, Modify, Save or Release.</summary>
    public static string Label(SettingDefinition shortcut) => HotkeyRules.Label(All.First(s => s.Setting.Key == shortcut.Key).Action);
}
