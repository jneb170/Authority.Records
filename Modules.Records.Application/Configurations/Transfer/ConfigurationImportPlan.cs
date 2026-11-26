using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>What an import does to one row. A string in the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ImportRowKind>))]
public enum ImportRowKind
{
    /// <summary>Not stored in the agency; the file's value is set.</summary>
    Add,

    /// <summary>Stored with another value; replaced by the file's.</summary>
    Change,

    /// <summary>The agency already has the file's value.</summary>
    Unchanged,

    /// <summary>Stored in the agency but absent from the file, which means the default: the stored value is removed.</summary>
    ResetToDefault,

    /// <summary>Left as it is, with the reason: kept by the application, not a setting the agency stored, not used in the state, or needing a permission the importer lacks.</summary>
    Skipped,

    /// <summary>The file's value is refused, with the reason. Any refused row stops the whole import.</summary>
    Refused,
}

/// <summary>One row of an import preview.</summary>
/// <param name="Title">The setting's title, or null for a key that is not a setting.</param>
public sealed record ImportRow(
    string Section,
    string Key,
    string? Title,
    ImportRowKind Kind,
    string? CurrentValue,
    string? IncomingValue,
    string? Reason);

/// <summary>
/// What importing a file would change in the caller's agency, without changing it (roadmap 1.26). Pass
/// <see cref="BaseFingerprint"/> to the import, which refuses if the agency's configuration changed since.
/// </summary>
/// <param name="StateOrTimeZoneDiffers">The file's state or time zone is not the agency's. Shown at the top of the preview: they change only when the import says so.</param>
/// <param name="CanImport">No row is refused.</param>
public sealed record ConfigurationImportPreview(
    string BaseFingerprint,
    ConfigurationSource Source,
    IReadOnlyList<string> Sections,
    string CurrentState,
    string? IncomingState,
    string? CurrentTimeZone,
    string? IncomingTimeZone,
    bool StateOrTimeZoneDiffers,
    bool ChangeStateAndTimeZone,
    IReadOnlyList<ImportRow> Rows,
    bool CanImport);

/// <summary>
/// Compares a document with an agency's stored settings (roadmap 1.26, spec "Preview"). The preview shows the result
/// and the import applies it, so both run exactly the same rules: the setting definitions, the legal floors of the state
/// the agency will be in, and the per-setting permission.
/// </summary>
internal static class ConfigurationImportPlan
{
    public static ConfigurationImportPreview Build(
        AgencyConfigurationDocument document,
        bool changeStateAndTimeZone,
        AgencySettings target,
        Guid agencyId,
        IAgencyRolePermissions roles,
        ICurrentUserContext? currentUser)
    {
        var incoming = (document.Settings ?? []).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        string? Incoming(string key) => incoming.TryGetValue(key, out var v) ? v : null;

        // The legal floors follow the state, so every value is checked against the state the agency will be in.
        var state = target.State;
        var incomingState = Incoming(ConfigurationKeys.AgencyState);
        if (changeStateAndTimeZone && incomingState is not null
            && SettingsCatalog.Get(ConfigurationKeys.AgencyState).Validate(incomingState) is null)
            state = StateProfile.FromConfigValue(SettingsCatalog.Get(ConfigurationKeys.AgencyState).Canonical(incomingState));
        var context = new SettingContext(state, agencyId, roles);

        var rows = new List<ImportRow>();
        if (document.Settings is not null)
        {
            foreach (var setting in document.Settings)
                rows.Add(PlanIncoming(setting, target, context, changeStateAndTimeZone, currentUser));

            // Stored but absent from the file: the file means the default.
            foreach (var stored in target.Stored.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                if (incoming.ContainsKey(stored.Key))
                    continue;
                if (PlanAbsent(stored, target, context, currentUser) is { } row)
                    rows.Add(row);
            }
        }

        var currentTimeZone = target.Effective(ConfigurationKeys.TimeZoneId);
        var incomingTimeZone = Incoming(ConfigurationKeys.TimeZoneId);
        var stateDiffers = incomingState is not null && !SameValue(ConfigurationKeys.AgencyState, incomingState, target.State.Code);
        var zoneDiffers = incomingTimeZone is not null && !SameValue(ConfigurationKeys.TimeZoneId, incomingTimeZone, currentTimeZone);

        return new ConfigurationImportPreview(
            Fingerprint(target),
            document.Source,
            document.Sections,
            target.State.Code,
            incomingState,
            currentTimeZone,
            incomingTimeZone,
            stateDiffers || zoneDiffers,
            changeStateAndTimeZone,
            rows,
            rows.All(r => r.Kind != ImportRowKind.Refused));
    }

    private static ImportRow PlanIncoming(
        ExportedSetting setting, AgencySettings target, SettingContext context, bool changeStateAndTimeZone, ICurrentUserContext? currentUser)
    {
        var definition = SettingsCatalog.Find(setting.Key);
        var current = target.Stored.FirstOrDefault(s => s.Key == setting.Key)?.Value;
        ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null) =>
            new(ConfigurationSections.Settings, setting.Key, definition?.Title, kind, current, incoming, reason);

        if (definition is null)
            return Row(ImportRowKind.Refused, setting.Value, $"{setting.Key} is not a setting.");
        if (definition.Scope == SettingScope.System)
            return Row(ImportRowKind.Skipped, setting.Value, "Kept by the application; never imported.");
        if (!MayChange(definition, currentUser))
            return KeptWithoutPermission(definition, current, target, context) is { } refusal
                ? Row(ImportRowKind.Refused, setting.Value, refusal)
                : Row(ImportRowKind.Skipped, setting.Value, $"Changing it needs the {definition.Permission} permission.");

        var value = definition.Canonical(setting.Value);
        if (IsStateOrTimeZone(definition.Key) && !changeStateAndTimeZone)
        {
            var kept = definition.Key == ConfigurationKeys.AgencyState ? target.State.Code : target.Effective(definition.Key);
            return SameValue(definition.Key, value, kept)
                ? Row(ImportRowKind.Unchanged, value)
                : Row(ImportRowKind.Skipped, value, "The agency keeps its own. Choose to change the state and time zone to import it.");
        }
        if (definition.NotApplicable(context.State) is not null)
            return Row(ImportRowKind.Skipped, value, $"Not used by an agency in {context.State.Name}.");
        if (definition.Validate(setting.Value, context) is { } error)
            return Row(ImportRowKind.Refused, value, error);

        if (current is null)
            return Row(ImportRowKind.Add, value);
        return string.Equals(current, value, StringComparison.Ordinal)
            ? Row(ImportRowKind.Unchanged, value)
            : Row(ImportRowKind.Change, value);
    }

    private static ImportRow? PlanAbsent(StoredSetting stored, AgencySettings target, SettingContext context, ICurrentUserContext? currentUser)
    {
        var definition = SettingsCatalog.Find(stored.Key);
        ImportRow Row(ImportRowKind kind, string? reason = null) =>
            new(ConfigurationSections.Settings, stored.Key, definition?.Title, kind, stored.Value, null, reason);

        if (definition is null)
            return Row(ImportRowKind.Skipped, "Not a setting; left as it is. Delete it on the settings page.");
        // Written by the application; an export never holds it, so its absence means nothing.
        if (definition.Scope == SettingScope.System)
            return null;
        if (definition.Required)
            return Row(ImportRowKind.Skipped, "A required setting the file does not hold; kept.");

        if (!MayChange(definition, currentUser))
            return KeptWithoutPermission(definition, stored.Value, target, context) is { } refusal
                ? Row(ImportRowKind.Refused, refusal)
                : Row(ImportRowKind.Skipped, $"Changing it needs the {definition.Permission} permission.");

        return Row(ImportRowKind.ResetToDefault);
    }

    /// <summary>
    /// A value the importer may not change is kept, so when the import changes the state it must still be allowed in
    /// the new one (the set command refuses a change of state over such a value too).
    /// </summary>
    private static string? KeptWithoutPermission(SettingDefinition definition, string? current, AgencySettings target, SettingContext context) =>
        current is not null && context.State.Code != target.State.Code && definition.Validate(current, context) is { } error
            ? $"{error} It is kept, because changing it needs the {definition.Permission} permission; change or reset it first."
            : null;

    private static bool MayChange(SettingDefinition definition, ICurrentUserContext? currentUser) =>
        definition.Permission == Permissions.AdminConfig || currentUser?.HasPermission(definition.Permission) == true;

    private static bool IsStateOrTimeZone(string key) =>
        key is ConfigurationKeys.AgencyState or ConfigurationKeys.TimeZoneId;

    private static bool SameValue(string key, string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(SettingsCatalog.Get(key).Canonical(a), SettingsCatalog.Get(key).Canonical(b), StringComparison.Ordinal);

    /// <summary>
    /// A hash of the agency's stored settings (System ones aside, which the application changes on its own), so an import
    /// can tell whether anything changed since its preview.
    /// </summary>
    public static string Fingerprint(AgencySettings target)
    {
        var text = new StringBuilder();
        foreach (var row in target.Stored
                     .Where(s => SettingsCatalog.Find(s.Key)?.Scope != SettingScope.System)
                     .OrderBy(s => s.Key, StringComparer.Ordinal))
            text.Append(row.Key.Length).Append(':').Append(row.Key).Append(row.Value.Length).Append(':').Append(row.Value).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
