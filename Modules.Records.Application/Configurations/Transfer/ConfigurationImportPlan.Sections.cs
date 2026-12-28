using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>A role the import gives exactly <see cref="Permissions"/> (its defaults, for a reset), each grant as stored.</summary>
/// <param name="Role">The role's key: for a role the import makes, the key it gives it.</param>
/// <param name="Name">What the agency calls the role, or will.</param>
/// <param name="Before">What the role holds now; nothing for one the import makes.</param>
/// <param name="New">What else a role the import makes is made with (roadmap 1.3R, R17); null for a role the agency has.</param>
internal sealed record RoleChange(string Role, string Name, IReadOnlySet<string> Before, IReadOnlySet<string> Permissions, NewRole? New = null)
{
    /// <summary>The grants after the import, each permission with its scope.</summary>
    public IReadOnlyDictionary<string, PermissionScope> Grants { get; } = PermissionScopes.Read(Permissions);

    /// <summary>The grants the change gives (<see cref="Roles.RoleGrants.Widened"/>).</summary>
    public IReadOnlyList<KeyValuePair<string, PermissionScope>> Widened { get; } =
        Roles.RoleGrants.Widened(PermissionScopes.Read(Before), PermissionScopes.Read(Permissions));
}

/// <summary>A role of the file's agency's own that this agency does not have, as the import makes it.</summary>
internal sealed record NewRole(string? Description, string? BasedOn);

/// <summary>A picklist item the import adds, changes or switches off.</summary>
internal sealed record PicklistChange(ImportRowKind Kind, string Type, string Value, string Label, int SortOrder, bool IsActive);

/// <summary>A picklist whose "a value must be chosen" flag the import sets.</summary>
internal sealed record PicklistRequiredChange(string Type, bool IsRequired);

/// <summary>A kind of letter whose opening and closing the import sets; both null puts back the supplied text.</summary>
internal sealed record LetterWordingChange(string Kind, string? Opening, string? Closing);

/// <summary>What an import would do: the rows the preview shows and the changes the import applies, from one comparison.</summary>
/// <param name="RolesAfter">The agency's roles as the import leaves them, which what it opens is judged by (roadmap 1.3R, R10).</param>
internal sealed record ConfigurationPlan(
    ConfigurationImportPreview Preview,
    IAgencyRolePermissions RolesAfter,
    IReadOnlyList<RoleChange> Roles,
    IReadOnlyList<PicklistChange> Picklists,
    IReadOnlyList<PicklistRequiredChange> PicklistRequired,
    IReadOnlyList<EntryTypeChange> EntryTypes,
    IReadOnlyList<LetterWordingChange> Letters,
    ChargeSearchChanges? ChargeSearch = null);

/// <summary>What an import does to the agency's shorthand and the charges it moved up (post-MVP item 11).</summary>
/// <param name="Set">The lines the import adds or changes, by their words.</param>
/// <param name="RemoveShorthands">The keys of the agency's lines the file leaves out.</param>
/// <param name="MovedUp">The charges moved up after the import, first place first; null when their list stays as it is.</param>
internal sealed record ChargeSearchChanges(
    IReadOnlyList<(string Words, IReadOnlyList<ChargeTarget> Finds, bool Enabled)> Set,
    IReadOnlyList<string> RemoveShorthands,
    IReadOnlyList<ExportedMovedUpCharge>? MovedUp)
{
    public bool Any => Set.Count > 0 || RemoveShorthands.Count > 0 || MovedUp is not null;
}

internal static partial class ConfigurationImportPlan
{
    /// <summary>
    /// The roles in the file, under the rules of the Roles page: an import never grants a permission the
    /// importer does not hold, so a file cannot hand out powers its importer lacks (spec, "Escalation guard"). A default role the
    /// agency changed that the file leaves out goes back to its defaults, under the same guard. A role the file's agency made for
    /// itself is one of this agency's with the same name, or is made here; one of this agency's own the file leaves out is left as it
    /// is, and none is ever retired, reinstated or deleted (roadmap 1.3R, R17).
    /// </summary>
    /// <param name="planned">Filled with each role the import changes or makes, by key.</param>
    /// <param name="keys">The file's own roles' keys, each with the key the role has in this agency: the roles the import makes are added.</param>
    private static IEnumerable<ImportRow> PlanRoles(
        IReadOnlyList<ExportedRole> roles, ConfigurationTarget target, Guid agencyId, ICurrentUserContext? currentUser,
        Dictionary<string, RoleChange> planned, Dictionary<string, string> keys)
    {
        var rows = new List<ImportRow>();
        var named = new HashSet<string>(StringComparer.Ordinal);

        foreach (var role in roles)
        {
            var fileKey = role.Role.Trim();
            if (Roles.AgencyRoleNames.IsCustomKey(fileKey))
            {
                rows.Add(PlanCustomRole(fileKey, role, target, agencyId, currentUser, planned, keys));
                continue;
            }

            var key = RoleNames.Agency.FirstOrDefault(r => string.Equals(r, fileKey, StringComparison.OrdinalIgnoreCase));
            if (key is null)
            {
                rows.Add(new(ConfigurationSections.Roles, role.Role, role.Role, ImportRowKind.Refused, null, null,
                    string.Equals(fileKey, RoleNames.Super, StringComparison.OrdinalIgnoreCase)
                        ? "The Super role is the same in every agency and is not configured." : $"{role.Role} is not a role."));
                continue;
            }
            named.Add(key);
            rows.Add(PlanDefaultRole(key, role, target, currentUser, planned));
        }

        // Changed in the agency, left out of the file: back to the defaults.
        foreach (var key in target.CustomizedRoles.Keys.Where(r => !named.Contains(r)).Order(StringComparer.Ordinal))
        {
            ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null, string? current = null) =>
                new(ConfigurationSections.Roles, key, target.NameOf(key), kind == ImportRowKind.Change ? ImportRowKind.ResetToDefault : kind, current, incoming, reason);
            // The default grants as stored, scopes included (1.3 PR 6 narrows some).
            rows.Add(target.Retired.Contains(key)
                ? Row(ImportRowKind.Skipped, null, RetiredRoleKept)
                : PlanRole(key, Roles.RoleGrants.StoredDefaults(key), target, currentUser, planned, Row));
        }
        return rows;
    }

    /// <summary>One of the code's roles in the file: its permissions are the agency's from then on, its name and description stay the agency's.</summary>
    private static ImportRow PlanDefaultRole(
        string key, ExportedRole role, ConfigurationTarget target, ICurrentUserContext? currentUser, Dictionary<string, RoleChange> planned)
    {
        var name = target.NameOf(key);
        ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null, string? current = null) =>
            new(ConfigurationSections.Roles, key, name, kind, current, incoming, reason);

        // A retired role is left as it is (roadmap 1.3R, R5): it grants nothing and keeps its grants until reinstated, which
        // is held to D37 and R10 for whoever holds it then.
        if (target.Retired.Contains(key))
            return Row(ImportRowKind.Skipped, null, RetiredRoleKept);
        if (GrantsRefusal(key, name, role, out var chosen) is { } refusal)
            return Row(ImportRowKind.Refused, null, refusal);
        var row = PlanRole(key, chosen, target, currentUser, planned, Row);
        return row.Kind == ImportRowKind.Refused ? row : Noted(row,
            // Only what could be a role's name is repeated: text the file made up never reads as this application's own words.
            role.Name?.Trim() is { Length: > 0 } called && called != name
                ? Roles.AgencyRoleNames.NameRefusal(called, key, []) is null
                    ? $"The file's agency calls it \"{called}\"; your agency's name for it stays."
                    : "The file gives it a name no role can have, which is not used; your agency's name for it stays." : null,
            role.Retired == true ? "It is retired in the file's agency; an import never retires a role, so yours stays in use." : null);
    }

    /// <summary>
    /// A role the file's agency made for itself (roadmap 1.3R, R17): this agency's own role of the same name, case ignored, or a new
    /// one. Whatever it is given is a grant, held to what any role's change is.
    /// </summary>
    private static ImportRow PlanCustomRole(
        string fileKey, ExportedRole role, ConfigurationTarget target, Guid agencyId, ICurrentUserContext? currentUser,
        Dictionary<string, RoleChange> planned, Dictionary<string, string> keys)
    {
        var called = role.Name?.Trim() ?? "";
        var own = target.CustomRoleCalled(called);
        var name = own?.DisplayName ?? called;
        var key = own?.RoleName ?? (called.Length == 0 ? fileKey
            : Roles.AgencyRoleNames.NewCustomKeyFor(agencyId, called, k => target.HasUsedKey(k) || planned.ContainsKey(k)));
        // A role that is not here and won't be made reads by the file's key: the one it would have had is no role's.
        ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null, string? current = null) =>
            new(ConfigurationSections.Roles, own is null && kind != ImportRowKind.Add ? fileKey : key, name.Length == 0 ? fileKey : name, kind,
                current ?? (own is null ? NoSuchRole : OwnPermissions), incoming, reason);

        if (called.Length == 0)
            return Row(ImportRowKind.Refused, null, "The file doesn't name this role. A role an agency made for itself is brought over by its name.");
        // Never retired nor reinstated by a file (R17), whichever side retired it.
        if (own?.IsRetired == true)
            return Row(ImportRowKind.Skipped, null, RetiredRoleKept);
        if (own is not null && role.Retired == true)
            return Row(ImportRowKind.Skipped, null, "Retired in the file's agency. An import never retires a role, so yours is left as it is.");
        // Not made here, so its name is held to nothing of this agency's; one that no role could have is not repeated.
        if (role.Retired == true)
            return Row(ImportRowKind.Skipped, null, "Retired in the file's agency, so it is not made here.")
                with { Title = Roles.AgencyRoleNames.NameRefusal(called, key: null, []) is null ? called : fileKey };
        if (own is null && Roles.AgencyRoleNames.NameRefusal(called, key: null, target.RoleRows) is { } nameRefusal)
            return Row(ImportRowKind.Refused, null, nameRefusal);
        if (GrantsRefusal(key, name, role, out var chosen) is { } refusal)
            return Row(ImportRowKind.Refused, null, refusal);
        if (own is not null)
        {
            var changed = PlanRole(key, chosen, target, currentUser, planned, Row);
            return changed.Kind == ImportRowKind.Refused ? changed : Noted(changed,
                role.Description?.Trim() is { Length: > 0 } text && text != own.Description
                    ? "The file describes it differently; your agency's description stays." : null);
        }

        if (Roles.AgencyRoleNames.DescriptionRefusal(role.Description) is { } descriptionRefusal)
            return Row(ImportRowKind.Refused, null, descriptionRefusal);
        var basedOn = role.BasedOn?.Trim() is { Length: > 0 } source ? source : null;
        if (basedOn is not null && !Roles.AgencyRoleNames.IsDefaultKey(basedOn))
            return Row(ImportRowKind.Refused, null, $"It says it is based on {basedOn}, which is not one of the code's roles.");
        if (target.CustomRoles.Count + planned.Values.Count(c => c.New is not null) >= Roles.AgencyRoleNames.MaxCustomRoles)
            return Row(ImportRowKind.Refused, null, Roles.AgencyRoleNames.NoMoreRoles);

        var granted = chosen.Order(StringComparer.Ordinal).ToList();
        var holds = granted.Count == 0 ? "no permissions" : Describe(granted, []);
        if (NotTheImportersToGive(new Dictionary<string, PermissionScope>(StringComparer.Ordinal), PermissionScopes.Read(chosen), currentUser) is { } notHeld)
            return Row(ImportRowKind.Refused, holds, notHeld);
        planned[key] = new RoleChange(key, name, new HashSet<string>(StringComparer.Ordinal), chosen, new NewRole(role.Description, basedOn));
        keys[fileKey] = key;
        // What it is based on decides what a reset gives it and which later defaults it is offered (R8), so the importer is told.
        return Noted(Row(ImportRowKind.Add, holds, "A new role of your agency. Nobody holds it until somebody is given it."),
            basedOn is null ? null : $"It is based on {target.NameOf(basedOn)}: a reset gives it what that role holds by default, and what a later version adds to that default is offered to it.",
            role.Description?.Trim() is { Length: > 0 } described ? $"Its description: \"{described}\"" : null);
    }

    // Of its own: a default role may be called it, which a row that refuses the name says.
    private const string NoSuchRole = "Your agency has made no role of this name";

    private const string OwnPermissions = "The agency's own permissions";

    /// <summary>
    /// The file's own roles' keys, each with the key of this agency's own role of the same name (roadmap 1.3R, R17): what a setting of
    /// the file that names roles means here. A role this agency does not have is left out.
    /// </summary>
    private static Dictionary<string, string> KeysHere(IReadOnlyList<ExportedRole>? roles, ConfigurationTarget target) =>
        (roles ?? [])
            .Select(r => (FileKey: r.Role.Trim(), Own: target.CustomRoleCalled(r.Name)))
            .Where(r => Roles.AgencyRoleNames.IsCustomKey(r.FileKey) && r.Own is not null)
            .ToDictionary(r => r.FileKey, r => r.Own!.RoleName, StringComparer.Ordinal);

    /// <summary>What the file's agency calls each of its own roles, by the file's key, as the name reads among others; none that no role could have.</summary>
    private static Dictionary<string, string> NamesInFile(IReadOnlyList<ExportedRole>? roles) =>
        (roles ?? [])
            .Where(r => Roles.AgencyRoleNames.IsCustomKey(r.Role.Trim()) && Roles.AgencyRoleNames.NameRefusal(r.Name, key: null, []) is null)
            .ToDictionary(r => r.Role.Trim(), r => Roles.NamedRoles.InAList(r.Name!.Trim()), StringComparer.Ordinal);

    /// <summary>
    /// Why a role cannot hold what the file gives it, whoever imports it, or null with <paramref name="chosen"/>, its grants as stored:
    /// what the Roles page refuses for a role.
    /// </summary>
    private static string? GrantsRefusal(string key, string name, ExportedRole role, out IReadOnlySet<string> chosen)
    {
        chosen = new HashSet<string>(StringComparer.Ordinal);

        // Each entry is a grant: a permission alone (agency scope), or permission@scope (roadmap 1.3, PR 5, D24). A permission
        // retired since the file was written (Permissions.Retired) is left out, as nobody holds it, so an older file still imports.
        var entries = (role.Permissions ?? []).Select(p => p.Trim())
            .Where(p => !Permissions.Retired.Contains(PermissionScopes.PermissionOf(p)))
            .ToList();
        var unknown = entries.Where(p => !Permissions.Agency.Contains(PermissionScopes.PermissionOf(p))).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            return $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a permission" : "are not permissions")} of an agency role.";
        var badScope = entries
            .Select(p => PermissionScopes.TryReadGrant(p, out var permission, out var scope)
                ? PermissionScopes.Refusal(permission, scope)
                : $"\"{p}\" names no scope: use own, assigned, unit, division or agency.")
            .OfType<string>()
            .FirstOrDefault();
        var twice = entries.GroupBy(PermissionScopes.PermissionOf, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (badScope is not null || twice is not null)
            return badScope ?? $"{twice!.Key} is granted twice: a role holds a permission at one scope.";

        var grants = Roles.RoleGrants.Stored(PermissionScopes.Read(entries));
        var locked = RolePermissions.LockedFor(key).Where(p => !grants.Contains(p)).Order(StringComparer.Ordinal).ToList();
        if (locked.Count > 0)
            return $"The {name} role always keeps {string.Join(", ", locked)}, {RolePermissions.WhyLocked(key)}.";
        // One that another role alone can hold (3.3 D18), as the Roles page refuses it.
        if (RolePermissions.CannotHold(key, grants.Select(PermissionScopes.PermissionOf)) is { } heldByAnother)
            return heldByAnother;
        // A permission only with what it requires (roadmap 1.3, D34), as the Roles page saves a role.
        if (PermissionCatalog.MissingRequirements(grants.Select(PermissionScopes.PermissionOf)) is { } lacks)
            return lacks;
        chosen = grants;
        return null;
    }

    /// <summary>Why an import leaves a retired role as it is (roadmap 1.3R, R5).</summary>
    internal const string RetiredRoleKept =
        "Retired in this agency: it grants nothing and keeps its permissions until reinstated, so the import leaves it as it is.";

    /// <summary>One role the agency has, given exactly <paramref name="chosen"/>.</summary>
    private static ImportRow PlanRole(
        string key, IReadOnlySet<string> chosen, ConfigurationTarget target, ICurrentUserContext? currentUser,
        Dictionary<string, RoleChange> planned, Func<ImportRowKind, string?, string?, string?, ImportRow> row)
    {
        var current = target.PermissionsOf(key);
        var now = target.CustomizedRoles.ContainsKey(key) || !Roles.AgencyRoleNames.IsDefaultKey(key)
            ? OwnPermissions : "The default permissions";
        var added = chosen.Except(current, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var removed = current.Except(chosen, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (added.Count == 0 && removed.Count == 0)
            return row(ImportRowKind.Unchanged, null, null, now);

        var change = Describe(added, removed);
        if (NotTheImportersToGive(PermissionScopes.Read(current), PermissionScopes.Read(chosen), currentUser) is { } notHeld)
            return row(ImportRowKind.Refused, change, notHeld, now);

        planned[key] = new RoleChange(key, target.NameOf(key), current, chosen);
        return row(ImportRowKind.Change, change, null, now);
    }

    /// <summary>
    /// Why the importer cannot take a role from <paramref name="before"/> to <paramref name="after"/>, or null: nobody grants what they
    /// do not hold, nor wider than they hold it (D37, PR 5), nor what they hold only until a date (1.3R PR 5b); narrowing a scope
    /// gives nothing.
    /// </summary>
    private static string? NotTheImportersToGive(
        IReadOnlyDictionary<string, PermissionScope> before, IReadOnlyDictionary<string, PermissionScope> after, ICurrentUserContext? currentUser)
    {
        var heldByImporter = currentUser is null
            ? new Dictionary<string, PermissionScope>()
            : Permissions.Agency.Where(currentUser.HasPermission)
                .Select(p => (Permission: p, Scope: currentUser.ScopeForGood(p)))
                .Where(p => p.Scope is not null)
                .ToDictionary(p => p.Permission, p => p.Scope!.Value, StringComparer.Ordinal);
        var notHeld = Roles.RoleGrants.NotHeldBy(Roles.RoleGrants.Widened(before, after), heldByImporter);
        return notHeld.Count == 0
            ? null
            : $"It would grant {string.Join(", ", notHeld)}, which you do not hold yourself, or hold only until a date (or whose module is switched off in this agency). "
              + "An import never hands out a permission its importer lacks.";
    }

    /// <summary>The row with each of <paramref name="notes"/> that says something after its reason.</summary>
    private static ImportRow Noted(ImportRow row, params string?[] notes) =>
        string.Join(' ', notes.Prepend(row.Reason).Where(n => !string.IsNullOrEmpty(n))) is { Length: > 0 } reason ? row with { Reason = reason } : row;

    private static string Describe(IReadOnlyList<string> added, IReadOnlyList<string> removed) =>
        string.Join("; ", new[]
        {
            added.Count > 0 ? "adds " + string.Join(", ", added) : null,
            removed.Count > 0 ? "removes " + string.Join(", ", removed) : null,
        }.OfType<string>());

    /// <summary>
    /// The wording of the letters to records requesters in the file (roadmap 3.4). A kind the file gives a text for takes it; a
    /// kind the agency wrote its own text for that the file leaves out goes back to the supplied text, as a setting the file
    /// leaves out goes back to its default. The supplied text is that of <paramref name="state"/>, the state the agency will
    /// be in, and a text equal to it is stored as none of the agency's own. A change of the text takes the attorney's review
    /// mark off, which the file never carries; a kind left unchanged keeps its mark.
    /// </summary>
    private static List<ImportRow> PlanLetters(
        IReadOnlyList<ExportedLetterWording> letters, ConfigurationTarget target, StateProfile state, List<LetterWordingChange> changes)
    {
        const string markNote = "Any review by your attorney is no longer recorded for this letter: mark the wording again once it is reviewed.";
        static string? Clean(string? text, string supplied) =>
            string.IsNullOrWhiteSpace(text) || text.Trim() == supplied ? null : text.Trim();
        static string? Shown(string? opening, string? closing) => opening is null && closing is null
            ? null
            : $"Opening: {opening ?? "(the supplied text)"} Closing: {closing ?? "(the supplied text)"}";
        static string Title(string kind) => $"Letter: {ReleaseLetters.Label(kind)}";

        var rows = new List<ImportRow>();
        var offered = ReleaseLetters.KindsFor(state);
        var inFile = new HashSet<string>(StringComparer.Ordinal);
        foreach (var letter in letters)
        {
            var kind = letter.Kind.Trim();
            inFile.Add(kind);
            var stored = target.LetterWordings.FirstOrDefault(w => w.Kind == kind);
            var current = Shown(stored?.Opening, stored?.Closing);
            if (!ReleaseLetters.Kinds.Contains(kind))
            {
                rows.Add(new(ConfigurationSections.Letters, kind, null, ImportRowKind.Skipped, null, null, "Not a letter this version writes."));
                continue;
            }
            if (!offered.Contains(kind))
            {
                rows.Add(new(ConfigurationSections.Letters, kind, Title(kind), ImportRowKind.Skipped, current, null,
                    $"This letter is not written in {state.Code}, so its wording is left as it is."));
                continue;
            }
            var supplied = ReleaseLetters.Supplied(kind, state);
            var (opening, closing) = (Clean(letter.Opening, supplied.Opening), Clean(letter.Closing, supplied.Closing));
            var incoming = Shown(opening, closing);
            if (opening is { Length: > ReleaseLetters.WordingMaxLength } || closing is { Length: > ReleaseLetters.WordingMaxLength })
            {
                rows.Add(new(ConfigurationSections.Letters, kind, Title(kind), ImportRowKind.Refused, current, null,
                    $"The opening and the closing of a letter are each at most {ReleaseLetters.WordingMaxLength} characters."));
                continue;
            }
            if (opening == stored?.Opening && closing == stored?.Closing)
            {
                rows.Add(new(ConfigurationSections.Letters, kind, Title(kind), ImportRowKind.Unchanged, current, incoming, null));
                continue;
            }
            changes.Add(new LetterWordingChange(kind, opening, closing));
            rows.Add(new(ConfigurationSections.Letters, kind, Title(kind),
                incoming is null ? ImportRowKind.ResetToDefault : stored is null ? ImportRowKind.Add : ImportRowKind.Change,
                current, incoming, markNote));
        }
        // The agency's own text for a kind the file leaves out: the file means the supplied text.
        foreach (var stored in target.LetterWordings.Where(w => !inFile.Contains(w.Kind) && (w.Opening is not null || w.Closing is not null)))
        {
            changes.Add(new LetterWordingChange(stored.Kind, null, null));
            rows.Add(new(ConfigurationSections.Letters, stored.Kind, Title(stored.Kind), ImportRowKind.ResetToDefault,
                Shown(stored.Opening, stored.Closing), null, markNote));
        }
        return rows;
    }

    /// <summary>
    /// The picklists in the file. Items are matched by value without regard to case, so every database behaves the same;
    /// an item the file leaves out is switched off, never deleted, because records use it. Official code tables are
    /// never imported, and a picklist the file leaves out is left as it is.
    /// </summary>
    private static IEnumerable<ImportRow> PlanPicklists(IReadOnlyList<ExportedPicklist> picklists, ConfigurationTarget target)
    {
        var rows = new List<ImportRow>();
        foreach (var picklist in picklists)
        {
            var type = picklist.Type.Trim();
            ImportRow TypeRow(ImportRowKind kind, string? reason, string? current = null, string? incoming = null) =>
                new(ConfigurationSections.Picklists, type, type, kind, current, incoming, reason);

            // A retired list (roadmap 1.13, D4): a file exported before it was retired would switch its items back on.
            if (PicklistTypes.Retired.SwitchedOff.Contains(type))
            {
                rows.Add(TypeRow(ImportRowKind.Skipped,
                    "A retired list: its items stay switched off, and a configuration file never changes it."));
                continue;
            }
            if (!PicklistTypes.All.Contains(type))
            {
                rows.Add(TypeRow(ImportRowKind.Refused, $"{type} is not a picklist."));
                continue;
            }
            if (OfficialPicklists.Contains(type))
            {
                rows.Add(TypeRow(ImportRowKind.Skipped,
                    "An official code table (NCIC or NIBRS): never changed by a configuration file. Load it from the Picklists page."));
                continue;
            }

            if (picklist.Required is { } required)
            {
                var now = target.PicklistRequired.TryGetValue(type, out var r) && r;
                // Keyed by the type alone, which no item row uses ("type: value"), so a value never collides with it.
                rows.Add(new ImportRow(ConfigurationSections.Picklists, type, $"{type}: a value is required",
                    now == required ? ImportRowKind.Unchanged : ImportRowKind.Change,
                    now ? "Required" : "Optional", required ? "Required" : "Optional", null));
            }

            // The region's lock on the list (roadmap 3.11, D31) holds for a file as it does on the Picklists page; whether a value is
            // required is still the agency's, above.
            if (target.LockedPicklists.Contains(type))
            {
                rows.Add(new ImportRow(ConfigurationSections.Picklists, $"{type}: items", $"{type}: its items", ImportRowKind.Skipped, null, null,
                    "Locked by the region: every agency uses the region's items, so the file's are not imported."));
                continue;
            }

            var stored = target.PicklistItems.Where(i => i.Type == type).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in picklist.Items ?? [])
            {
                var value = item.Value.Trim();
                var label = item.Label.Trim();
                seen.Add(value);
                var existing = stored.FirstOrDefault(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
                ImportRow Row(ImportRowKind kind, string? reason = null) =>
                    new(ConfigurationSections.Picklists, $"{type}: {existing?.Value ?? value}", label, kind,
                        existing is null ? null : Summary(existing.Label, existing.SortOrder, existing.IsActive),
                        Summary(label, item.SortOrder, item.IsActive), reason);

                if (Domain.Entities.PicklistItem.IsAlwaysOn(type, existing?.Value ?? value) && !item.IsActive)
                {
                    rows.Add(Row(ImportRowKind.Refused,
                        $"{Domain.Entities.PicklistItem.AlwaysOnKind(type)}: it cannot be switched off. Its label can change."));
                    continue;
                }
                if (existing is null)
                {
                    rows.Add(Row(ImportRowKind.Add));
                    continue;
                }
                rows.Add(Row(existing.Label == label && existing.SortOrder == item.SortOrder && existing.IsActive == item.IsActive
                    ? ImportRowKind.Unchanged : ImportRowKind.Change));
            }

            foreach (var existing in stored.Where(i => i.IsActive && !seen.Contains(i.Value)))
            {
                rows.Add(new ImportRow(ConfigurationSections.Picklists, $"{type}: {existing.Value}", existing.Label,
                    existing.CannotBeSwitchedOff ? ImportRowKind.Skipped : ImportRowKind.Deactivate,
                    Summary(existing.Label, existing.SortOrder, existing.IsActive), null,
                    existing.CannotBeSwitchedOff
                        ? $"{Domain.Entities.PicklistItem.AlwaysOnKind(type)}: it stays on."
                        : "Not in the file: switched off, kept on the records that use it."));
            }
        }
        return rows;
    }

    private static string Summary(string label, int sortOrder, bool isActive) =>
        $"{label} (order {sortOrder}{(isActive ? string.Empty : ", off")})";

    /// <summary>The picklist changes the rows describe, for the import to apply.</summary>
    private static (List<PicklistChange> Items, List<PicklistRequiredChange> Required) PicklistChanges(
        IReadOnlyList<ExportedPicklist> picklists, ConfigurationTarget target, IReadOnlyList<ImportRow> rows)
    {
        var items = new List<PicklistChange>();
        var required = new List<PicklistRequiredChange>();
        var byKey = rows.Where(r => r.Section == ConfigurationSections.Picklists).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Kind);

        foreach (var picklist in picklists)
        {
            var type = picklist.Type.Trim();
            if (picklist.Required is { } isRequired && byKey.GetValueOrDefault(type) == ImportRowKind.Change)
                required.Add(new PicklistRequiredChange(type, isRequired));
            if (target.LockedPicklists.Contains(type))
                continue;

            var stored = target.PicklistItems.Where(i => i.Type == type).ToList();
            foreach (var item in picklist.Items ?? [])
            {
                var value = item.Value.Trim();
                var existing = stored.FirstOrDefault(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
                var key = $"{type}: {existing?.Value ?? value}";
                var kind = byKey.GetValueOrDefault(key, ImportRowKind.Skipped);
                if (kind is ImportRowKind.Add or ImportRowKind.Change)
                    items.Add(new PicklistChange(kind, type, existing?.Value ?? value, item.Label.Trim(), item.SortOrder, item.IsActive));
            }
            foreach (var existing in stored)
                if (byKey.GetValueOrDefault($"{type}: {existing.Value}") == ImportRowKind.Deactivate)
                    items.Add(new PicklistChange(ImportRowKind.Deactivate, type, existing.Value, existing.Label, existing.SortOrder, false));
        }
        return (items, required);
    }

    /// <summary>
    /// The agency's roles as they will be after the import, for the settings that depend on them and for what the import opens: a
    /// changed role holds what the plan gives it, each permission at its scope, and a role the import makes is one of the agency's.
    /// A retired role is never planned, so it grants nothing here either.
    /// </summary>
    private sealed class ProjectedRoles(IAgencyRolePermissions inner, IReadOnlyDictionary<string, RoleChange> planned) : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            planned.TryGetValue(role, out var change) ? change.Grants.Keys.ToHashSet(StringComparer.Ordinal) : inner.For(agencyId, role);

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role) =>
            planned.TryGetValue(role, out var change) ? change.Grants : inner.GrantsFor(agencyId, role);

        public IReadOnlyDictionary<string, PermissionScope> KeptGrantsFor(Guid agencyId, string role) =>
            planned.TryGetValue(role, out var change) ? change.Grants : inner.KeptGrantsFor(agencyId, role);

        // The agency's active roles (1.3R, R12), and those the import makes after them, as the newest of its own.
        public IReadOnlyList<string> ActiveRoles(Guid agencyId) =>
            [.. inner.ActiveRoles(agencyId), .. planned.Values.Where(c => c.New is not null).Select(c => c.Role)];

        public IReadOnlyCollection<string> RetiredRoles(Guid agencyId) => inner.RetiredRoles(agencyId);

        public bool HasRole(Guid agencyId, string role) => planned.ContainsKey(role) || inner.HasRole(agencyId, role);

        public string NameOf(Guid agencyId, string role) =>
            planned.TryGetValue(role, out var change) ? change.Name : inner.NameOf(agencyId, role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            ActiveRoles(agencyId).Prepend(RoleNames.Super).Any(r => isInRole(r) && For(agencyId, r).Contains(permission));

        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>
    /// The agency's shorthand and the charges it moved up (post-MVP item 11), under the rules of the Charges page, for the state
    /// the agency will be in. The file holds the whole list: a line with the same words is changed, a new one added, and one of
    /// the agency's the file leaves out removed, which puts a supplied shorthand back as supplied. A line that means nothing in
    /// this state (a state code where the state publishes no list, a supplied shorthand switched off that this state does not
    /// have) is skipped and the agency's own line for those words, if any, stays. The charges moved up are taken in the file's
    /// order; a charge is told by the state's code or by its statute and name, so the file needs no catalog row to exist here.
    /// </summary>
    private static (List<ImportRow> Rows, ChargeSearchChanges Changes) PlanChargeSearch(
        ExportedChargeSearch file, ConfigurationTarget target, StateProfile state)
    {
        var rows = new List<ImportRow>();
        var set = new List<(string Words, IReadOnlyList<ChargeTarget> Finds, bool Enabled)>();
        var remove = new List<string>();
        static string Shown(IEnumerable<string> finds, bool enabled)
        {
            var text = string.Join(", ", finds);
            return enabled ? text : text.Length == 0 ? "Off" : $"Off ({text})";
        }
        ImportRow Line(string words, ImportRowKind kind, string? current, string? incoming, string? reason = null) =>
            new(ConfigurationSections.ChargeSearch, $"shorthand: {ChargeShorthand.Normalize(words)}", $"Shorthand \u201c{words.Trim()}\u201d", kind, current, incoming, reason);

        var inFile = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in file.Shorthands ?? [])
        {
            var key = ChargeShorthand.Normalize(line.Words);
            inFile.Add(key);
            var stored = target.Shorthands.FirstOrDefault(e => e.Key == key);
            var current = stored is null ? null : Shown(stored.FindList.Select(t => t.ToString()), stored.IsEnabled);
            var typed = (line.Finds ?? []).Select(f => f.Trim()).ToList();
            var incoming = Shown(typed, line.Enabled);

            if (ChargeShorthandRules.Problem(typed, line.Enabled) is { } problem)
            {
                rows.Add(Line(line.Words, ImportRowKind.Refused, current, incoming, problem));
                continue;
            }
            var targets = typed.Select(f => ChargeTarget.TryParse(f, out var t) ? t : default).Distinct().ToList();
            if (targets.Any(t => t.IsStateCode) && !state.HasDpsOffenseCodeList)
            {
                rows.Add(Line(line.Words, ImportRowKind.Skipped, current, incoming,
                    $"It names a charge by a state code, and {state.Name} publishes no list of offense codes here: left as it is."));
                continue;
            }
            if (!line.Enabled && targets.Count == 0 && state.ChargeSearch.Find(key) is null)
            {
                rows.Add(Line(line.Words, ImportRowKind.Skipped, current, incoming,
                    $"It only switches off a supplied shorthand, and {state.Name} has none for these words: left as it is."));
                continue;
            }

            var same = stored is not null && stored.IsEnabled == line.Enabled && stored.FindList.SequenceEqual(targets);
            rows.Add(Line(line.Words, stored is null ? ImportRowKind.Add : same ? ImportRowKind.Unchanged : ImportRowKind.Change, current,
                Shown(targets.Select(t => t.ToString()), line.Enabled)));
            if (!same)
                set.Add((line.Words.Trim(), targets, line.Enabled));
        }
        foreach (var stored in target.Shorthands.Where(e => !inFile.Contains(e.Key)))
        {
            rows.Add(Line(stored.Words, ImportRowKind.ResetToDefault, Shown(stored.FindList.Select(t => t.ToString()), stored.IsEnabled), null,
                state.ChargeSearch.Find(stored.Key) is null
                    ? "Not in the file: the agency's line is removed."
                    : "Not in the file: the agency's line is removed, and the supplied shorthand is as supplied again."));
            remove.Add(stored.Key);
        }

        var charges = new List<ExportedMovedUpCharge>();
        foreach (var charge in file.MovedUp ?? [])
        {
            // Told by a state code where the state publishes none: no charge here could ever be it.
            if (!string.IsNullOrWhiteSpace(charge.StateCode) && !state.HasDpsOffenseCodeList)
                rows.Add(new(ConfigurationSections.ChargeSearch, $"moved up: {charge.Key}", $"Moved up: {charge.OffenseName.Trim()}", ImportRowKind.Skipped,
                    null, null, $"It is named by a state code, and {state.Name} publishes no list of offense codes here: left out."));
            else
                charges.Add(charge);
        }
        var movedChanged = false;
        for (var i = 0; i < charges.Count; i++)
        {
            var charge = charges[i];
            var stored = target.MovedUp.FirstOrDefault(e => e.Key == charge.Key);
            var kind = stored is null ? ImportRowKind.Add : stored.Place == i + 1 ? ImportRowKind.Unchanged : ImportRowKind.Change;
            movedChanged |= kind != ImportRowKind.Unchanged;
            rows.Add(new(ConfigurationSections.ChargeSearch, $"moved up: {charge.Key}", $"Moved up: {charge.OffenseName.Trim()}", kind,
                stored is null ? null : $"Place {stored.Place}", $"Place {i + 1}", null));
        }
        var keys = charges.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var stored in target.MovedUp.Where(e => !keys.Contains(e.Key)))
        {
            movedChanged = true;
            rows.Add(new(ConfigurationSections.ChargeSearch, $"moved up: {stored.Key}", $"Moved up: {stored.OffenseName}", ImportRowKind.ResetToDefault,
                $"Place {stored.Place}", null, "Not in the file: no longer moved up."));
        }

        return (rows, new ChargeSearchChanges(set, remove, movedChanged ? charges : null));
    }
}
