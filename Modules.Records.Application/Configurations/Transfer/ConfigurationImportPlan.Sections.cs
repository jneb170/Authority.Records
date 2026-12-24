using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>A role the import gives exactly <see cref="Permissions"/> (its defaults, for a reset).</summary>
internal sealed record RoleChange(string Role, IReadOnlySet<string> Permissions);

/// <summary>A picklist item the import adds, changes or switches off.</summary>
internal sealed record PicklistChange(ImportRowKind Kind, string Type, string Value, string Label, int SortOrder, bool IsActive);

/// <summary>A picklist whose "a value must be chosen" flag the import sets.</summary>
internal sealed record PicklistRequiredChange(string Type, bool IsRequired);

/// <summary>What an import would do: the rows the preview shows and the changes the import applies, from one comparison.</summary>
internal sealed record ConfigurationPlan(
    ConfigurationImportPreview Preview,
    IReadOnlyList<RoleChange> Roles,
    IReadOnlyList<PicklistChange> Picklists,
    IReadOnlyList<PicklistRequiredChange> PicklistRequired);

internal static partial class ConfigurationImportPlan
{
    /// <summary>
    /// The roles in the file, under the rules of the Roles page and one more: an import never grants a permission the
    /// importer does not hold, so a file cannot hand out powers its importer lacks (spec, "Escalation guard"). A role the
    /// agency changed that the file leaves out goes back to its defaults, under the same guard.
    /// </summary>
    private static IEnumerable<ImportRow> PlanRoles(
        IReadOnlyList<ExportedRole> roles, ConfigurationTarget target, ICurrentUserContext? currentUser,
        Dictionary<string, IReadOnlySet<string>> planned)
    {
        var rows = new List<ImportRow>();
        var named = new HashSet<string>(StringComparer.Ordinal);

        foreach (var role in roles)
        {
            var name = RoleNames.Agency.FirstOrDefault(r => string.Equals(r, role.Role.Trim(), StringComparison.OrdinalIgnoreCase));
            ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null, string? current = null) =>
                new(ConfigurationSections.Roles, name ?? role.Role, name ?? role.Role, kind, current, incoming, reason);

            if (name is null)
            {
                rows.Add(Row(ImportRowKind.Refused, null, string.Equals(role.Role.Trim(), RoleNames.Super, StringComparison.OrdinalIgnoreCase)
                    ? "The Super role is the same in every agency and is not configured." : $"{role.Role} is not a role."));
                continue;
            }
            named.Add(name);

            // A retired role is left as it is (roadmap 1.3R, R5): it grants nothing and keeps its grants until reinstated, which
            // is held to D37 and R10 for whoever holds it then.
            if (target.Retired.Contains(name))
            {
                rows.Add(Row(ImportRowKind.Skipped, null, RetiredRoleKept));
                continue;
            }

            // Each entry is a grant: a permission alone (agency scope), or permission@scope (roadmap 1.3, PR 5, D24). A permission
            // retired since the file was written (Permissions.Retired) is left out, as nobody holds it, so an older file still imports.
            var entries = (role.Permissions ?? []).Select(p => p.Trim())
                .Where(p => !Permissions.Retired.Contains(PermissionScopes.PermissionOf(p)))
                .ToList();
            var unknown = entries.Where(p => !Permissions.Agency.Contains(PermissionScopes.PermissionOf(p))).Order(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
            {
                rows.Add(Row(ImportRowKind.Refused, null, $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a permission" : "are not permissions")} of an agency role."));
                continue;
            }
            var badScope = entries
                .Select(p => PermissionScopes.TryReadGrant(p, out var permission, out var scope)
                    ? PermissionScopes.Refusal(permission, scope)
                    : $"\"{p}\" names no scope: use own, assigned, unit, division or agency.")
                .OfType<string>()
                .FirstOrDefault();
            var twice = entries.GroupBy(PermissionScopes.PermissionOf, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (badScope is not null || twice is not null)
            {
                rows.Add(Row(ImportRowKind.Refused, null, badScope ?? $"{twice!.Key} is granted twice: a role holds a permission at one scope."));
                continue;
            }
            var chosen = Roles.RoleGrants.Stored(PermissionScopes.Read(entries));
            var locked = RolePermissions.LockedFor(name).Where(p => !chosen.Contains(p)).Order(StringComparer.Ordinal).ToList();
            if (locked.Count > 0)
            {
                rows.Add(Row(ImportRowKind.Refused, null,
                    $"The {name} role always keeps {string.Join(", ", locked)}, {RolePermissions.WhyLocked(name)}."));
                continue;
            }
            // One that another role alone can hold (3.3 D18), as the Roles page refuses it.
            if (RolePermissions.CannotHold(name, chosen.Select(PermissionScopes.PermissionOf)) is { } heldByAnother)
            {
                rows.Add(Row(ImportRowKind.Refused, null, heldByAnother));
                continue;
            }
            // A permission only with what it requires (roadmap 1.3, D34), as the Roles page saves a role.
            if (PermissionCatalog.MissingRequirements(chosen.Select(PermissionScopes.PermissionOf)) is { } lacks)
            {
                rows.Add(Row(ImportRowKind.Refused, null, lacks));
                continue;
            }
            rows.Add(PlanRole(name, chosen, target, currentUser, planned, Row));
        }

        // Changed in the agency, left out of the file: back to the defaults.
        foreach (var name in target.CustomizedRoles.Keys.Where(r => !named.Contains(r)).Order(StringComparer.Ordinal))
        {
            ImportRow Row(ImportRowKind kind, string? incoming, string? reason = null, string? current = null) =>
                new(ConfigurationSections.Roles, name, name, kind == ImportRowKind.Change ? ImportRowKind.ResetToDefault : kind, current, incoming, reason);
            if (target.Retired.Contains(name))
            {
                rows.Add(Row(ImportRowKind.Skipped, null, RetiredRoleKept));
                continue;
            }
            // The default grants as stored, scopes included (1.3 PR 6 narrows some).
            rows.Add(PlanRole(name, Roles.RoleGrants.StoredDefaults(name), target, currentUser, planned, Row));
        }
        return rows;
    }

    /// <summary>Why an import leaves a retired role as it is (roadmap 1.3R, R5).</summary>
    internal const string RetiredRoleKept =
        "Retired in this agency: it grants nothing and keeps its permissions until reinstated, so the import leaves it as it is.";

    private static ImportRow PlanRole(
        string name, IReadOnlySet<string> chosen, ConfigurationTarget target, ICurrentUserContext? currentUser,
        Dictionary<string, IReadOnlySet<string>> planned, Func<ImportRowKind, string?, string?, string?, ImportRow> row)
    {
        var current = target.PermissionsOf(name);
        var now = target.CustomizedRoles.ContainsKey(name) ? "The agency's own permissions" : "The default permissions";
        var added = chosen.Except(current, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var removed = current.Except(chosen, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (added.Count == 0 && removed.Count == 0)
            return row(ImportRowKind.Unchanged, null, null, now);

        // Nobody grants what they do not hold, nor wider than they hold it (D37, PR 5); narrowing a scope gives nothing.
        var heldByImporter = currentUser is null
            ? new Dictionary<string, PermissionScope>()
            : Permissions.Agency.Where(currentUser.HasPermission)
                // A permission whose scope cannot be told (the roles changed between the two answers) grants only at own.
                .ToDictionary(p => p, p => currentUser.ScopeOf(p) ?? PermissionScope.Own, StringComparer.Ordinal);
        var notHeld = Roles.RoleGrants.NotHeldBy(
            Roles.RoleGrants.Widened(PermissionScopes.Read(current), PermissionScopes.Read(chosen)), heldByImporter);
        var change = Describe(added, removed);
        if (notHeld.Count > 0)
            return row(ImportRowKind.Refused, change,
                $"It would grant {string.Join(", ", notHeld)}, which you do not hold yourself (or whose module is switched off in this agency). "
                + "An import never hands out a permission its importer lacks.", now);

        planned[name] = chosen;
        return row(ImportRowKind.Change, change, null, now);
    }

    private static string Describe(IReadOnlyList<string> added, IReadOnlyList<string> removed) =>
        string.Join("; ", new[]
        {
            added.Count > 0 ? "adds " + string.Join(", ", added) : null,
            removed.Count > 0 ? "removes " + string.Join(", ", removed) : null,
        }.OfType<string>());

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

    /// <summary>The roles as they will be after the import, for the settings that depend on them.</summary>
    private sealed class ProjectedRoles(IAgencyRolePermissions inner, IReadOnlyDictionary<string, IReadOnlySet<string>> planned) : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            planned.TryGetValue(role, out var permissions) ? permissions : inner.For(agencyId, role);

        // The agency's active roles (1.3R, R12): a retired role grants nothing, whatever the file plans for it.
        public IReadOnlyList<string> ActiveRoles(Guid agencyId) => inner.ActiveRoles(agencyId);

        public IReadOnlyCollection<string> RetiredRoles(Guid agencyId) => inner.RetiredRoles(agencyId);

        public bool HasRole(Guid agencyId, string role) => inner.HasRole(agencyId, role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            ActiveRoles(agencyId).Prepend(RoleNames.Super).Any(r => isInRole(r) && For(agencyId, r).Contains(permission));

        public void Invalidate(Guid agencyId) { }
    }
}
