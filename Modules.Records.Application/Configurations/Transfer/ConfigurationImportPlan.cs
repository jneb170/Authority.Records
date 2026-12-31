using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Evidence;
using Modules.Records.Application.Retention;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>What an import does to one row. A string in the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ImportRowKind>))]
public enum ImportRowKind
{
    /// <summary>Not stored in the agency; the file's value is set.</summary>
    Add,

    /// <summary>Stored with another value; replaced by the file's.</summary>
    Change,

    /// <summary>The agency already has the file's value, or of its own what the file's agency had from its region or by default.</summary>
    Unchanged,

    /// <summary>
    /// Stored in the agency but absent from the file, which means none of its own: the stored value is removed, and the agency
    /// has its region's value or the default.
    /// </summary>
    ResetToDefault,

    /// <summary>A picklist item the agency has but the file leaves out: switched off, never deleted, because records use it.</summary>
    Deactivate,

    /// <summary>
    /// Left as it is, with the reason: kept by the application, not a setting the agency stored, not used in the state, kept out
    /// of use by the region's lock, the region's to set, or needing a permission the importer lacks.
    /// </summary>
    Skipped,

    /// <summary>The file's value is refused, with the reason. Any refused row stops the whole import.</summary>
    Refused,
}

/// <summary>One row of an import preview.</summary>
/// <param name="Title">The setting's title, or null for a key that is not a setting.</param>
/// <param name="CurrentValue">What the agency stores of its own; null when nothing.</param>
/// <param name="Reason">Why the row is what it is, or what to know before importing it; null when there is nothing to say.</param>
/// <param name="RegionValue">
/// The value the agency's region gives it (roadmap 3.11), in use where the agency stores none of its own or a lock keeps its
/// own out; null where the region gives it none.
/// </param>
/// <param name="Locked">
/// Whether the import locks the value against the agency's roles and people (roadmap 3.11, D20); null where it leaves the lock as it is.
/// </param>
/// <param name="CurrentNames">For a setting that names roles by key (roadmap 1.3R, R16): <paramref name="CurrentValue"/> by the roles' names. Null for any other row.</param>
/// <param name="IncomingNames">As <paramref name="CurrentNames"/>, for <paramref name="IncomingValue"/>.</param>
public sealed record ImportRow(
    string Section,
    string Key,
    string? Title,
    ImportRowKind Kind,
    string? CurrentValue,
    string? IncomingValue,
    string? Reason,
    string? RegionValue = null,
    bool? Locked = null,
    string? CurrentNames = null,
    string? IncomingNames = null);

/// <summary>
/// What importing a file would change in the caller's agency, without changing it (roadmap 1.26). Pass
/// <see cref="BaseFingerprint"/> to the import with the same file and choice of state and time zone; the import refuses if
/// any of them, or the agency's configuration, changed since.
/// </summary>
/// <param name="StateOrTimeZoneDiffers">The file's state or time zone is not the agency's. Shown at the top of the preview: they change only when the import says so.</param>
/// <param name="Sections">The sections compared: those the file lists and the import was asked for. A section the caller may not change is still listed, its rows Skipped.</param>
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
internal static partial class ConfigurationImportPlan
{
    /// <param name="sections">The sections to compare; null for every section the file lists.</param>
    public static ConfigurationImportPreview Build(
        AgencyConfigurationDocument document,
        IReadOnlyCollection<string>? sections,
        bool changeStateAndTimeZone,
        ConfigurationTarget configuration,
        Guid agencyId,
        IAgencyRolePermissions roles,
        ICurrentUserContext? currentUser) =>
        Plan(document, sections, changeStateAndTimeZone, configuration, agencyId, roles, currentUser).Preview;

    /// <summary>The preview, and the role and picklist changes it describes, for the import to apply.</summary>
    public static ConfigurationPlan Plan(
        AgencyConfigurationDocument document,
        IReadOnlyCollection<string>? sections,
        bool changeStateAndTimeZone,
        ConfigurationTarget configuration,
        Guid agencyId,
        IAgencyRolePermissions roles,
        ICurrentUserContext? currentUser)
    {
        var target = configuration.Settings;
        // Only a section the file lists is compared, and so only it can be imported.
        var chosen = (sections ?? document.Sections ?? []).Where(s => document.Sections?.Contains(s) == true)
            .Distinct(StringComparer.Ordinal).ToList();
        var rows = new List<ImportRow>();

        // Roles first: the settings are checked against the roles the agency will have (LockTakeoverRoles may name only
        // roles that edit records), and name the file's own roles by the keys they have here (roadmap 1.3R, R17).
        var plannedRoles = new Dictionary<string, RoleChange>(StringComparer.Ordinal);
        var roleKeys = KeysHere(document.Roles, configuration);
        var namesInFile = NamesInFile(document.Roles);
        if (chosen.Contains(ConfigurationSections.Roles))
            rows.AddRange(MaySection(ConfigurationSections.Roles, currentUser)
                ?? PlanRoles(document.Roles ?? [], configuration, agencyId, currentUser, plannedRoles, roleKeys));
        var rolesAfter = plannedRoles.Count == 0 ? roles : new ProjectedRoles(roles, plannedRoles);

        var fileSettings = Upgraded(document.Settings, out var convertedFrom)?
            .Select(s => SettingsCatalog.Find(s.Key)?.NamesRoles == true
                ? s with { Value = Roles.NamedRoles.Keyed(Roles.NamedRoles.Mapped(s.Value, roleKeys), rolesAfter, agencyId) }
                : s)
            .ToList();
        var incoming = (fileSettings ?? []).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        string? Incoming(string key) => incoming.TryGetValue(key, out var v) ? v : null;

        // The legal floors follow the state, so every value is checked against the state the agency will be in.
        var state = target.State;
        var incomingState = Incoming(ConfigurationKeys.AgencyState);
        if (changeStateAndTimeZone && incomingState is not null
            && SettingsCatalog.Get(ConfigurationKeys.AgencyState).Validate(incomingState) is null)
            state = StateProfile.FromConfigValue(SettingsCatalog.Get(ConfigurationKeys.AgencyState).Canonical(incomingState));
        var context = new SettingContext(state, agencyId, rolesAfter, configuration.NibrsCargoTheftLocked);

        if (fileSettings is not null && chosen.Contains(ConfigurationSections.Settings))
        {
            var layers = new AgencyLayers(target, context);
            // The settings whose loosening waits (roadmap 1.11, D27), one the file leaves out going back to its default.
            var delayed = SettingWaits.PlanTogether(
                target, SettingWaits.Delayed.ToDictionary(d => d.Key, d => Incoming(d.Key) is { } v ? d.Canonical(v) : null, StringComparer.Ordinal), state);
            foreach (var setting in fileSettings)
                rows.Add(PlanIncoming(setting, target, layers, context, changeStateAndTimeZone, currentUser, delayed, namesInFile,
                    convertedFrom.GetValueOrDefault(setting.Key), configuration.HoldsEvidence));

            // Stored but absent from the file: the file means none of the agency's own.
            foreach (var stored in target.StoredRows.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                if (incoming.ContainsKey(stored.Key))
                    continue;
                if (PlanAbsent(stored, target, context, currentUser, delayed) is { } row)
                    rows.Add(KeptWhereTheRegionsDiffer(row, document, layers));
            }
            // At its default with a change waiting (roadmap 1.11, D27): the file means the default, so the change is withdrawn.
            foreach (var definition in SettingWaits.Delayed.Where(d =>
                         !incoming.ContainsKey(d.Key) && target.StoredValue(d.Key) is null && target.Waiting(d.Key) is not null))
                rows.Add(PlanAbsent(definition, null, target, context, currentUser, delayed)!);
            LeaveOutSharedShortcuts(rows, target);
            CompareLayers(rows, document, incoming, layers, context.State, currentUser);
        }

        // The takeover roles after the import must still edit records once the roles change: the file's value was checked
        // against the new roles above, but a value the file leaves out (the default, after a reset) or the agency keeps
        // (settings not imported, or a value of the file's that is) is checked here.
        var takeover = SettingsCatalog.Get(ConfigurationKeys.LockTakeoverRoles);
        var settingsChosen = fileSettings is not null && chosen.Contains(ConfigurationSections.Settings);
        var takeoverFromFile = settingsChosen && incoming.ContainsKey(takeover.Key);
        var takeoverKept = !settingsChosen
            || rows.Exists(r => r.Section == ConfigurationSections.Settings && r.Key == takeover.Key && r.Kind == ImportRowKind.Skipped);
        if (plannedRoles.Count > 0 && (takeoverKept || !takeoverFromFile))
        {
            var after = takeoverKept ? target.Effective(takeover.Key) : takeover.Default(state);
            if (takeover.CheckForAgency?.Invoke(after ?? string.Empty, context) is { } kept)
            {
                rows.RemoveAll(r => r.Section == ConfigurationSections.Settings && r.Key == takeover.Key);
                rows.Add(new ImportRow(ConfigurationSections.Settings, takeover.Key, takeover.Title, ImportRowKind.Refused,
                    target.StoredValue(takeover.Key), after, $"{kept} Name the takeover roles in the file's settings, or keep records.write on those roles."));
            }
        }

        // Roles are stored by key and read by name: those the agency has now by their names now, the file's by theirs after it.
        var contextNow = context with { Roles = roles };
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Section == ConfigurationSections.Settings && SettingsCatalog.Find(rows[i].Key) is { NamesRoles: true } naming)
                rows[i] = rows[i] with { CurrentNames = naming.Shown(rows[i].CurrentValue, contextNow), IncomingNames = naming.Shown(rows[i].IncomingValue, context, namesInFile) };

        var picklistChanges = (Items: new List<PicklistChange>(), Required: new List<PicklistRequiredChange>());
        if (chosen.Contains(ConfigurationSections.Picklists))
        {
            if (MaySection(ConfigurationSections.Picklists, currentUser) is { } skipped)
                rows.AddRange(skipped);
            else
            {
                var picklistRows = PlanPicklists(document.Picklists ?? [], configuration).ToList();
                rows.AddRange(picklistRows);
                picklistChanges = PicklistChanges(document.Picklists ?? [], configuration, picklistRows);
            }
        }

        var letterChanges = new List<LetterWordingChange>();
        if (chosen.Contains(ConfigurationSections.Letters))
            rows.AddRange(PlanLetters(document.Letters ?? [], configuration, state, letterChanges));

        // The shorthand and the charges moved up, by the rules of the state the agency will be in.
        ChargeSearchChanges? chargeSearch = null;
        if (chosen.Contains(ConfigurationSections.ChargeSearch) && document.ChargeSearch is { } fileChargeSearch)
        {
            if (MaySection(ConfigurationSections.ChargeSearch, currentUser) is { } skipped)
                rows.AddRange(skipped);
            else
            {
                var planned = PlanChargeSearch(fileChargeSearch, configuration, state);
                rows.AddRange(planned.Rows);
                chargeSearch = planned.Changes;
            }
        }

        // The agency's "What happened?" list (roadmap 4.13, entry by type, E6), its charges found in the state the agency will be in.
        var entryTypeChanges = new List<EntryTypeChange>();
        if (chosen.Contains(ConfigurationSections.EntryTypes))
            rows.AddRange(MaySection(ConfigurationSections.EntryTypes, currentUser)
                ?? configuration.EntryTypes.Plan(document.EntryTypes ?? [], state, entryTypeChanges));

        var currentTimeZone = target.Effective(ConfigurationKeys.TimeZoneId);
        var incomingTimeZone = chosen.Contains(ConfigurationSections.Settings) ? Incoming(ConfigurationKeys.TimeZoneId) : null;
        if (!chosen.Contains(ConfigurationSections.Settings))
            incomingState = null;
        var stateDiffers = incomingState is not null && !SameValue(ConfigurationKeys.AgencyState, incomingState, target.State.Code);
        var zoneDiffers = incomingTimeZone is not null && !SameValue(ConfigurationKeys.TimeZoneId, incomingTimeZone, currentTimeZone);

        var preview = new ConfigurationImportPreview(
            configuration.Fingerprint(document, chosen, changeStateAndTimeZone,
                // With the scope each is held at for good (PR 5; 1.3R PR 5b): a narrower one changes which grants the importer may
                // make, and so does one held only until a date.
                currentUser is null ? null : string.Join(' ', Permissions.Agency.Where(currentUser.HasPermission)
                    .Select(p => currentUser.ScopeForGood(p) is { } scope ? PermissionScopes.Grant(p, scope) : $"{p}@dated"))),
            document.Source,
            chosen,
            target.State.Code,
            incomingState,
            currentTimeZone,
            incomingTimeZone,
            stateDiffers || zoneDiffers,
            changeStateAndTimeZone,
            rows,
            rows.All(r => r.Kind != ImportRowKind.Refused));
        return new ConfigurationPlan(
            preview,
            rolesAfter,
            plannedRoles.Values.ToList(),
            picklistChanges.Items,
            picklistChanges.Required,
            entryTypeChanges,
            letterChanges,
            chargeSearch);
    }

    /// <summary>
    /// The file's settings, with each print-section list a file exported before they were stored as the sections left
    /// out (<see cref="LegacyPrintSectionSettings"/>) converted to its new key, as the migration converted the stored
    /// lists, unless the file also holds the new key (then the old key is refused as not a setting). A kept list the old
    /// rules refused goes to the new key as it is, and the same rules refuse it there. <paramref name="convertedFrom"/>
    /// gives, by new key, the file's own setting each converted one came from, for the preview to name.
    /// </summary>
    private static IReadOnlyList<ExportedSetting>? Upgraded(
        IReadOnlyList<ExportedSetting>? settings, out IReadOnlyDictionary<string, ExportedSetting> convertedFrom)
    {
        var converted = new Dictionary<string, ExportedSetting>(StringComparer.Ordinal);
        convertedFrom = converted;
        if (settings is null)
            return null;
        var keys = settings.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var upgraded = new List<ExportedSetting>(settings.Count);
        foreach (var setting in settings)
        {
            if (LegacyPrintSectionSettings.Find(setting.Key) is { } legacy && !keys.Contains(legacy.NewKey))
            {
                converted[legacy.NewKey] = setting;
                upgraded.Add(new ExportedSetting(legacy.NewKey, LegacyPrintSectionSettings.LeftOut(legacy, setting.Value) ?? setting.Value));
            }
            else
            {
                upgraded.Add(setting);
            }
        }
        return upgraded;
    }

    /// <summary>
    /// Two actions never end up with the same keys (roadmap 3.11, D15): judged on all the rows together, because each is allowed
    /// by itself and two may change places. The one left out is said with why, and the rest of the file is still imported.
    /// </summary>
    private static void LeaveOutSharedShortcuts(List<ImportRow> rows, AgencySettings target)
    {
        var changes = rows
            .Where(r => r.Section == ConfigurationSections.Settings && SettingsCatalog.Find(r.Key)?.Kind == SettingKind.KeyCombination
                        && r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault)
            .ToDictionary(r => r.Key, r => r.Kind == ImportRowKind.ResetToDefault ? null : r.IncomingValue, StringComparer.Ordinal);
        if (changes.Count == 0)
            return;
        foreach (var (key, why) in AgencyShortcuts.Clashes(target, changes))
        {
            var at = rows.FindIndex(r => r.Section == ConfigurationSections.Settings && r.Key == key);
            rows[at] = rows[at] with { Kind = ImportRowKind.Skipped, Reason = $"{why} This one is left as it is.", Locked = null };
        }
    }

    /// <summary>Whether the import compares the file's <paramref name="section"/>: it is chosen, and the caller may change it.</summary>
    internal static bool Compares(
        string section, AgencyConfigurationDocument document, IReadOnlyCollection<string>? sections, ICurrentUserContext? currentUser) =>
        document.Sections?.Contains(section) == true && sections?.Contains(section) != false && MaySection(section, currentUser) is null;

    /// <summary>One Skipped row for a section the caller may not change, or null when they may.</summary>
    private static ImportRow[]? MaySection(string section, ICurrentUserContext? currentUser) =>
        ConfigurationSections.PermissionFor(section) is { } permission && currentUser?.HasPermission(permission) != true
            ? [new ImportRow(section, section, null, ImportRowKind.Skipped, null, null,
                $"Importing the {ConfigurationSections.Words(section)} needs the {permission} permission, so they are left as they are.")]
            : null;

    /// <param name="convertedFrom">The file's own setting this one was converted from (<see cref="Upgraded"/>), or null.</param>
    private static ImportRow PlanIncoming(
        ExportedSetting setting, AgencySettings target, AgencyLayers layers, SettingContext context, bool changeStateAndTimeZone, ICurrentUserContext? currentUser,
        IReadOnlyDictionary<string, SettingWaits.Move> delayed, IReadOnlyDictionary<string, string> namesInFile,
        ExportedSetting? convertedFrom = null, bool holdsEvidence = false)
    {
        var definition = SettingsCatalog.Find(setting.Key);
        var current = target.StoredRows.FirstOrDefault(s => s.Key == setting.Key)?.Value;
        // A converted row says what the file holds, as its value is not the file's.
        var from = convertedFrom is null
            ? null
            : $"The file holds {convertedFrom.Key} \"{convertedFrom.Value}\", the sections kept, from before they were stored as the sections left out.";
        ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null) =>
            new(ConfigurationSections.Settings, setting.Key, definition?.Title, kind, current, incoming,
                from is null ? reason : reason is null ? from : $"{reason} {from}");

        // A setting that was retired (roadmap 1G.0 PR 22, A25): a file from before still names it. It is left out, and the row says where
        // the choice is made now; refusing it would refuse the whole of an older file.
        if (definition is null && ConfigurationKeys.RetiredSettings.TryGetValue(setting.Key, out var retired))
            return new(ConfigurationSections.Settings, setting.Key, null, ImportRowKind.Skipped, CurrentValue: null, setting.Value, retired);
        if (definition is null)
            return Row(ImportRowKind.Refused, setting.Value, $"{setting.Key} is not a setting.");
        if (definition.Scope == SettingScope.System)
            return Row(ImportRowKind.Skipped, setting.Value, "Kept by the application; never imported.");
        // An export never holds one (roadmap 1.4, D20): a file that does was edited, and is not the way to change it. The row
        // does not show the agency's value: reading it takes audit.manage (GetAuditSettingsQuery), and the preview only
        // admin.config, so a hand-made file naming AuditPurgeSuspended does not tell an importer that a hold is on.
        if (definition.Scope == SettingScope.Audit)
            return new(ConfigurationSections.Settings, setting.Key, definition.Title, ImportRowKind.Skipped, CurrentValue: null, setting.Value,
                "An audit setting, changed only by an audit manager; never imported.");
        // An export never holds one either (roadmap 3.11, D4), and an import never writes a region's row (D17).
        if (!SettingLayerRules.HeldByAgency(definition))
            return new(ConfigurationSections.Settings, setting.Key, definition.Title, ImportRowKind.Skipped, CurrentValue: null, setting.Value,
                $"{SettingWrites.NotTheAgencysRefusal(definition.Key)} It is never imported.");
        if (definition.IdentifiesAgency)
            return Row(ImportRowKind.Skipped, setting.Value, "It identifies one agency, so it is never imported; your agency keeps its own.");
        if (!MayChange(definition, currentUser))
        {
            if (KeptWithoutPermission(definition, current, target, context) is { } refusal)
                return Row(ImportRowKind.Refused, setting.Value, refusal);
            // Somebody who has the permission would meet the region's lock next, so both are said.
            var lockedOut = definition.Validate(setting.Value, context) is null ? layers.LockRefusal(definition, definition.Canonical(setting.Value)) : null;
            return Row(ImportRowKind.Skipped, setting.Value, $"Changing it needs the {definition.Permission} permission.{(lockedOut is null ? "" : $" {lockedOut}")}");
        }

        var value = definition.Canonical(setting.Value);
        // What of the value means something here: another agency's own roles do not (roadmap 3.11, D21).
        string? leftOut = null;
        if (definition.Validate(setting.Value) is null)
        {
            var missing = definition.NamesRoles
                ? string.Join(", ", Roles.NamedRoles.NotHere(value, context.Roles, context.AgencyId).Select(k => namesInFile.GetValueOrDefault(k, k)))
                : "";
            if (definition.PartUsableHere(value, context) is not { } part)
                return Row(ImportRowKind.Skipped, value, $"It names only roles your agency has not made: {missing}.");
            leftOut = part == value ? null : $"Left out, as your agency has made no such role: {missing}.";
            value = part;
        }
        // The set command measures the stored form against the column; so does the import.
        if (value.Length > ConfigurationKeys.MaxValueLength)
            return Row(ImportRowKind.Refused, value, $"{setting.Key} is longer than {ConfigurationKeys.MaxValueLength} characters.");
        // A state or time zone the agency keeps must still be one: the file is refused rather than misdescribed.
        if (IsStateOrTimeZone(definition.Key) && definition.Validate(setting.Value) is { } invalid)
            return Row(ImportRowKind.Refused, value, invalid);
        if (IsStateOrTimeZone(definition.Key) && !changeStateAndTimeZone)
        {
            var kept = definition.Key == ConfigurationKeys.AgencyState ? target.State.Code : target.Effective(definition.Key);
            return SameValue(definition.Key, value, kept)
                ? Row(ImportRowKind.Unchanged, value)
                : Row(ImportRowKind.Skipped, value, "The agency keeps its own. Choose to change the state and time zone to import it.");
        }
        // As the set command asks (roadmap 1.11, D27): a change of state takes the state's evidence floors with it.
        if (definition.Key == ConfigurationKeys.AgencyState && holdsEvidence && context.State.Code != target.State.Code
            && currentUser?.HasPermission(Permissions.EvidenceManage) != true)
            return Row(ImportRowKind.Refused, value, EvidenceStateChange.Refusal);
        // The same of the state's records schedule (roadmap 1.20R, D6).
        if (definition.Key == ConfigurationKeys.AgencyState && context.State.Code != target.State.Code
            && RetentionStateChange.LetsRecordsGo(target) && currentUser?.HasPermission(Permissions.RetentionApprove) != true)
            return Row(ImportRowKind.Refused, value, RetentionStateChange.Refusal);
        if (definition.NotApplicable(context.State) is not null)
            return Row(ImportRowKind.Skipped, value, $"Not used by an agency in {context.State.Name}.");
        if (definition.Validate(value, context) is { } error)
            return Row(ImportRowKind.Refused, value, error);

        // A move that needs a permission besides the setting's own (OrganizationScope back to AgencyWide needs admin.roles).
        if (MissingToMove(definition, target, value, currentUser) is { } needed)
            return Row(ImportRowKind.Skipped, value, $"Changing it to this value needs the {needed} permission as well.");
        if (AgencyConfiguration.EndsSecondPerson(definition.Key, current, value))
            return Row(ImportRowKind.Skipped, value, AgencyConfiguration.EndNeedsSecondPerson);

        // The agency's lock over its roles and people (roadmap 3.11, D20), where the file says and the setting can have one.
        var fileLock = SettingLayerRules.AgencyMayLock(definition) ? setting.Locked : null;
        var wasLocked = current is not null && target.Row(definition)?.Locked == true;

        // A value the region's lock would keep out of use is not written (roadmap 3.11, D17); one stricter than its limit is (D8).
        if (layers.LockRefusal(definition, value) is { } locked)
            return current is not null && SameStored(definition, current, value)
                ? Row(ImportRowKind.Unchanged, value, $"{locked} Your agency has this value already; it is kept and not used."
                    + (fileLock is null || fileLock == wasLocked ? "" : wasLocked ? " Your agency's lock on it is kept too." : " The file's lock on it is not imported."))
                : Row(ImportRowKind.Skipped, value, current is null ? $"{locked} It is not imported."
                    : layers.OwnIsLockedOut(definition) ? $"{locked} It is not imported; the value your agency has is kept and not used, as now."
                    : $"{locked} It is not imported; your agency keeps the value it has.");

        // What the import loosens of these waits, as it does when it is saved by hand (roadmap 1.11, D27).
        if (delayed.TryGetValue(definition.Key, out var move))
            return SettingWaits.Refusal(definition, move) is { } tooLong
                ? Row(ImportRowKind.Refused, value, tooLong)
                : Row(!move.ChangesAnything ? ImportRowKind.Unchanged : current is null ? ImportRowKind.Add : ImportRowKind.Change, value, WaitReason(move));

        var note = string.Join(' ', new[]
        {
            leftOut,
            fileLock is null || fileLock == wasLocked ? null
            : fileLock == true ? "It is locked too, so a role or a person can't have their own."
            : "Its lock is lifted, so a role or a person may have their own.",
        }.OfType<string>()) is { Length: > 0 } said ? said : null;
        if (current is null)
            return Row(ImportRowKind.Add, value, note) with { Locked = fileLock };
        return SameStored(definition, current, value) && (fileLock is null || fileLock == wasLocked)
            ? Row(ImportRowKind.Unchanged, value, note)
            : Row(ImportRowKind.Change, value, note) with { Locked = fileLock };
    }

    /// <summary>What a change does to a setting whose loosening waits (roadmap 1.11, D27), or null when it takes effect at once.</summary>
    private static string? WaitReason(SettingWaits.Move move) =>
        move.Waiting is { } waiting
            ? move.StartsAWait
                ? $"What it loosens takes effect {SettingWaits.Wait.Days} days after the import; what it tightens, at once."
                : $"A change to this value waits already and takes effect on {waiting.TakesEffectAtUtc:yyyy-MM-dd} (UTC)."
            : move.WithdrawsAWait ? "It also withdraws the change that waits." : null;

    private static ImportRow? PlanAbsent(
        StoredSetting stored, AgencySettings target, SettingContext context, ICurrentUserContext? currentUser,
        IReadOnlyDictionary<string, SettingWaits.Move> delayed) =>
        SettingsCatalog.Find(stored.Key) is { } definition
            ? PlanAbsent(definition, stored.Value, target, context, currentUser, delayed)
            // A retired setting's row is kept for the release before, which reads it (roadmap 1G.0 PR 22, A25): nothing to say or to delete.
            : ConfigurationKeys.RetiredSettings.ContainsKey(stored.Key)
                ? null
                : new ImportRow(ConfigurationSections.Settings, stored.Key, null, ImportRowKind.Skipped, stored.Value, null,
                    "Not a setting; left as it is. Delete it on the settings page.");

    /// <param name="stored">The agency's own value; null for one at its default whose change waits.</param>
    private static ImportRow? PlanAbsent(
        SettingDefinition definition, string? stored, AgencySettings target, SettingContext context, ICurrentUserContext? currentUser,
        IReadOnlyDictionary<string, SettingWaits.Move> delayed)
    {
        ImportRow Row(ImportRowKind kind, string? reason = null) =>
            new(ConfigurationSections.Settings, definition.Key, definition.Title, kind, stored, null, reason);

        // Written by the application; an export never holds it, so its absence means nothing.
        if (definition.Scope == SettingScope.System)
            return null;
        // An audit setting is never exported either (roadmap 1.4, D20), and never reset by an import.
        if (definition.Scope == SettingScope.Audit)
            return null;
        // Nor is one the agency may not hold (roadmap 3.11, D4); its row, if there is one, is not read either.
        if (!SettingLayerRules.HeldByAgency(definition))
            return null;
        // Never in an export, so its absence means nothing: kept, and not worth a row.
        if (definition.IdentifiesAgency)
            return null;
        if (definition.Required)
            return Row(ImportRowKind.Skipped, "A required setting the file does not hold; kept.");

        if (!MayChange(definition, currentUser))
            return KeptWithoutPermission(definition, stored, target, context) is { } refusal
                ? Row(ImportRowKind.Refused, refusal)
                : Row(ImportRowKind.Skipped, $"Changing it needs the {definition.Permission} permission.");

        if (MissingToMove(definition, target, null, currentUser) is { } needed)
            return Row(ImportRowKind.Skipped, $"Resetting it to its default needs the {needed} permission as well.");
        if (AgencyConfiguration.EndsSecondPerson(definition.Key, stored, null))
            return Row(ImportRowKind.Skipped, AgencyConfiguration.EndNeedsSecondPerson);

        return delayed.TryGetValue(definition.Key, out var move)
            ? Row(move.ChangesAnything ? ImportRowKind.ResetToDefault : ImportRowKind.Unchanged, WaitReason(move))
            : Row(ImportRowKind.ResetToDefault, stored is not null && SettingLayerRules.AgencyMayLock(definition) && target.Row(definition)?.Locked == true
                ? "Its lock is removed with it." : null);
    }

    /// <summary>
    /// The permission besides the setting's own that storing <paramref name="value"/> (null: none) needs and the importer
    /// lacks; null when none. The value in use is asked for only where it decides: this reader answers no shortcut.
    /// </summary>
    private static string? MissingToMove(SettingDefinition definition, AgencySettings target, string? value, ICurrentUserContext? currentUser) =>
        definition.AlsoNeedsToChange is not null
        && definition.PermissionToMove(target.Effective(definition.Key), definition.Resolve(value, target.State)) is { } permission
        && currentUser?.HasPermission(permission) != true ? permission : null;

    /// <summary>
    /// A value the importer may not change is kept, so when the import changes the state it must still meet the new
    /// state's floor: the same check the set command makes before a change of state.
    /// </summary>
    private static string? KeptWithoutPermission(SettingDefinition definition, string? current, AgencySettings target, SettingContext context) =>
        current is not null && context.State.Code != target.State.Code && definition.StateMinimum is not null
        && definition.CheckForAgency?.Invoke(definition.Canonical(current), context) is { } error
            ? $"{error} It is kept, because changing it needs the {definition.Permission} permission; change or reset it first."
            : null;

    /// <summary>The stored value already is the incoming one: the same text, or for a list whose order is not the point the same codes in any order.</summary>
    private static bool SameStored(SettingDefinition definition, string current, string value)
    {
        if (string.Equals(current, value, StringComparison.Ordinal))
            return true;
        if (definition.Kind != SettingKind.ChoiceList || definition.Ordered)
            return false;
        static HashSet<string> Codes(string v) => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return Codes(definition.Canonical(current)).SetEquals(Codes(value));
    }

    private static bool MayChange(SettingDefinition definition, ICurrentUserContext? currentUser) =>
        definition.Permission == Permissions.AdminConfig || currentUser?.HasPermission(definition.Permission) == true;

    private static bool IsStateOrTimeZone(string key) =>
        key is ConfigurationKeys.AgencyState or ConfigurationKeys.TimeZoneId;

    private static bool SameValue(string key, string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(SettingsCatalog.Get(key).Canonical(a), SettingsCatalog.Get(key).Canonical(b), StringComparison.Ordinal);
}
