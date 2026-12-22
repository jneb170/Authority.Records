using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>What the layers above an agency say about an import (roadmap 3.11, D17): its region's values and the states' defaults.</summary>
internal static partial class ConfigurationImportPlan
{
    /// <summary>
    /// Adds to the settings' rows what the agency has from its region, where a value removed goes back to, which value is another
    /// state's default, and where the two agencies' regions differ. It changes what is said, never what an import writes.
    /// </summary>
    /// <param name="inFile">The settings the file holds as its agency's own, by key.</param>
    /// <param name="state">The state the agency will be in.</param>
    private static void CompareLayers(
        List<ImportRow> rows, AgencyConfigurationDocument document, IReadOnlyDictionary<string, string> inFile, AgencyLayers layers, StateProfile state,
        ICurrentUserContext? currentUser)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { Section: ConfigurationSections.Settings } row || SettingsCatalog.Find(row.Key) is not { } definition)
                continue;
            if (SettingLayerRules.HeldByRegion(definition) && layers.Inherited(definition) is { Source: SettingSource.Region } regions)
                row = row with { RegionValue = regions.Value };
            if (row.Kind == ImportRowKind.ResetToDefault && row.RegionValue is { } back)
                row = Noting(row, layers.OwnIsLockedOut(definition)
                    ? $"Your region's value, {back}, is in use now, because the region locked it. The value your agency has is removed, so it does not come back if the lock is lifted."
                    : $"Your agency goes back to its region's value, {back}.");
            if (row.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.Unchanged && row.IncomingValue is { } value
                && AnotherStatesDefault(definition, value, state, document.Source?.State) is { } note)
                row = Noting(row, note);
            rows[i] = row;
        }

        if (document.Inherited is null)
            return;
        foreach (var definition in SettingsCatalog.All.Where(SettingLayerRules.HeldByRegion))
            CompareRegions(rows, definition, HadThere(document, definition)!, inFile.GetValueOrDefault(definition.Key), layers, currentUser);
        // From another version, or edited by hand. What the agency has is not shown: the key may be one the preview may not read.
        // A row the setting has already says what happens to it.
        foreach (var item in document.Inherited.Where(i => SettingsCatalog.Find(i.Key) is not { } d || !SettingLayerRules.HeldByRegion(d)))
            if (IndexOf(rows, item.Key) < 0)
                rows.Add(new ImportRow(ConfigurationSections.Settings, item.Key, null, ImportRowKind.Skipped, null, item.Value,
                    "The file's agency had it from its region, but a region can't set it here. Nothing is imported."));
    }

    /// <summary>
    /// What the file's agency had of a setting where it used no value of its own: its region's value, or the default where the
    /// region gave none. Null for a file from before it said so (roadmap 3.11 PR 7).
    /// </summary>
    private static WithoutOwn? HadThere(AgencyConfigurationDocument document, SettingDefinition definition) =>
        document.Inherited is not { } inherited ? null
        : inherited.FirstOrDefault(i => i.Key == definition.Key) is { } item ? new(definition.Canonical(item.Value), FromRegion: true, item.Locked)
        : new(definition.Default(UsStates.Normalize(document.Source?.State) is { } code ? new StateProfile(code) : StateProfile.Unknown), FromRegion: false, Locked: false);

    private sealed record WithoutOwn(string? Value, bool FromRegion, bool Locked);

    /// <summary>
    /// A value of the agency's own that the file leaves out is kept, for a setting a region may hold, where it is what the file's
    /// agency had in use and this agency would otherwise have another, from its region or by default: removing it would make the two differ, and undo what the preview asked for
    /// (<see cref="CompareRegions"/>). One the region's lock has put aside is removed like any other.
    /// </summary>
    private static ImportRow KeptWhereTheRegionsDiffer(ImportRow row, AgencyConfigurationDocument document, AgencyLayers layers)
    {
        if (row.Kind != ImportRowKind.ResetToDefault || SettingsCatalog.Find(row.Key) is not { } definition
            || !SettingLayerRules.HeldByRegion(definition) || HadThere(document, definition) is not { } there
            || !definition.SameValue(row.CurrentValue, there.Value) || definition.SameValue(there.Value, layers.Inherited(definition).Value)
            || layers.OwnIsLockedOut(definition))
            return row;
        return row with
        {
            Kind = ImportRowKind.Unchanged,
            IncomingValue = there.Value,
            Reason = $"The file's agency had {there.Value} {From(there)}. Your agency has the same value of its own and keeps it, because without it yours would have {layers.Inherited(definition).Value ?? "none"}.",
        };
    }

    private static string From(WithoutOwn there) => there.FromRegion ? "from its region" : "as the default";

    private static int IndexOf(List<ImportRow> rows, string key) =>
        rows.FindIndex(r => r.Section == ConfigurationSections.Settings && r.Key == key);

    /// <summary>
    /// What the file's agency had from its region, or did not have, beside what this agency will have. An import never writes it:
    /// the region's administrator sets a region's value, and an agency's own is this agency's to choose.
    /// </summary>
    /// <param name="ownInFile">The value the file holds as its agency's own; null when none.</param>
    private static void CompareRegions(
        List<ImportRow> rows, SettingDefinition definition, WithoutOwn there, string? ownInFile, AgencyLayers layers, ICurrentUserContext? currentUser)
    {
        var at = IndexOf(rows, definition.Key);
        if (at >= 0 && rows[at].Kind == ImportRowKind.Refused)
            return;
        // What this agency will have in use once the file is imported.
        var after =
            at >= 0 && rows[at] is { Kind: ImportRowKind.Add or ImportRowKind.Change, IncomingValue: { } written } ? new SettingInUse(written, SettingSource.Agency)
            : at >= 0 && rows[at].Kind == ImportRowKind.ResetToDefault ? layers.Inherited(definition)
            : layers.InUse(definition);

        if (ownInFile is not null)
        {
            // Both in the file: the agency's own value was put aside there by its region's lock.
            if (at >= 0 && there is { FromRegion: true, Locked: true } && !definition.SameValue(ownInFile, there.Value) && !definition.SameValue(after.Value, there.Value))
                rows[at] = Noting(rows[at], $"In the file's agency its own value was not in use: its region had locked {there.Value}.");
            return;
        }

        var same = definition.SameValue(there.Value, after.Value);
        // Nothing to say where the two are the same, nor to compare where neither region gives a value.
        if (same || (!there.FromRegion && after.Source != SettingSource.Region))
            return;
        if (at >= 0)
            rows[at] = Noting(rows[at], Difference());
        else
            rows.Add(new ImportRow(ConfigurationSections.Settings, definition.Key, definition.Title, ImportRowKind.Skipped,
                CurrentValue: null, there.FromRegion ? there.Value : null, Difference(),
                after.Source == SettingSource.Region ? after.Value : null));

        string Difference()
        {
            var whose = after.Source switch
            {
                SettingSource.Region => "from its region",
                SettingSource.Agency => "of its own",
                _ => "as the default",
            };
            return $"The file's agency had {there.Value ?? "none"} {From(there)}{(there.Locked ? ", which had locked it" : "")}; yours will have {after.Value ?? "none"} {whose}. "
                + "An import never sets a region's value. "
                + WhoMay();
        }

        string WhoMay()
        {
            if (!SettingLayerRules.HeldByAgency(definition) || there.Value is not { } value)
                return "Only a region administrator can change this one.";
            if (definition.Validate(value) is not null)
                return "It is not a value this setting takes here.";
            if (layers.LockRefusal(definition, value) is not null)
                return "Only a region administrator can change this one.";
            return MayChange(definition, currentUser)
                ? $"Set {value} for your agency if it should have it too."
                : $"Setting it for your agency needs the {definition.Permission} permission.";
        }
    }

    /// <summary>
    /// What to say of a value that is another state's default and not this agency's (roadmap 3.11 PR 3): stored in a Texas
    /// agency, an adult age of 17 stays 17 in a state whose adults are 18 until somebody changes it. The file's own state is
    /// named where it is one of them; otherwise only a default that a state has of its own, never the product's, which most
    /// states share. Null when there is nothing to point out.
    /// </summary>
    private static string? AnotherStatesDefault(SettingDefinition definition, string value, StateProfile state, string? fileState)
    {
        var mine = definition.Default(state);
        if (definition.Required || definition.SameValue(value, mine))
            return null;
        var elsewhere = UsStates.All.Select(s => new StateProfile(s.Code))
            .Where(s => definition.SameValue(value, definition.Default(s))).ToList();
        var from = UsStates.Normalize(fileState);
        var named = elsewhere.Where(s => s.Code == from).ToList();
        if (named.Count == 0 && !definition.SameValue(value, definition.Default(StateProfile.Unknown)))
            named = elsewhere;
        if (named.Count == 0)
            return null;
        // A notice's text is a paragraph; the row shows it already.
        var instead = mine is { Length: > 0 and <= 40 } ? $", where it is {mine}" : string.Empty;
        return $"This is the default in {string.Join(", ", named.Select(s => s.Name))}, not in {state.Name}{instead}. Check that your agency means it: once stored, it stays until someone changes it.";
    }

    private static ImportRow Noting(ImportRow row, string note) =>
        row with { Reason = row.Reason is null ? note : $"{row.Reason} {note}" };
}
