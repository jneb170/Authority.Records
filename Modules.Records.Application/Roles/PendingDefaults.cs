using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The permissions a role's default gained since the role was last saved, and who may accept each into it (roadmap 1.3R, R9).
/// One reading for the list (<c>GetAgencyRolesQuery</c>) and the acceptance (<c>AcceptDefaultPermissionsCommand</c>), so the
/// screen offers what the server takes. One rule only the save knows: a separation of duties the agency enforces can still refuse
/// an acceptance, naming the two permissions.
/// </summary>
/// <remarks>
/// Accepting is a grant under D37: the editor holds the permission at least at the default's scope. The owner's exception (1.3R,
/// question 3) lets any role editor accept, as the code's grant, a permission that is outside
/// <see cref="RolePermissions.RestrictedAccess"/> and outside the Administration and Audit modules, into a role they do not hold.
/// </remarks>
public static class PendingDefaults
{
    /// <summary>
    /// What <paramref name="role"/>'s default (R8: its own, or a custom role's <c>BasedOn</c> default) holds now, did not hold
    /// when the role was last saved (<see cref="RoleGrants.DefaultsSeen"/>) and the role does not hold: each at the default's
    /// scope, in the catalogue's order. None for a role that follows its default, was made empty, or is retired. A permission the
    /// default held already and now holds at another scope is not pending: only permissions added are.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, PermissionScope>> Of(string role, AgencyRole? row)
    {
        if (row is not { IsCustomized: true, IsRetired: false })
            return [];
        var seen = RoleGrants.DefaultsSeen(row).Select(PermissionScopes.PermissionOf).ToHashSet(StringComparer.Ordinal);
        var held = RoleGrants.Held(role, row);
        var defaults = RoleGrants.DefaultsOf(role, row);
        return Permissions.Agency
            .Where(p => defaults.ContainsKey(p) && !seen.Contains(p) && !held.ContainsKey(p))
            .Select(p => new KeyValuePair<string, PermissionScope>(p, defaults[p]))
            .ToList();
    }

    /// <summary>
    /// Each permission of <see cref="Of"/> with whether an editor may accept it.
    /// </summary>
    /// <param name="editorHolds">What the editor's roles grant in the agency, with the widest scope of each (D37).</param>
    /// <param name="editorHoldsRole">Whether the editor holds the role: nobody uses the exception on their own role.</param>
    public static IReadOnlyList<PendingDefault> Read(
        string role, AgencyRole? row, IReadOnlyDictionary<string, PermissionScope> editorHolds, bool editorHoldsRole)
    {
        var pending = Of(role, row);
        if (pending.Count == 0)
            return [];
        var held = RoleGrants.Held(role, row);
        var read = pending.Select(p =>
        {
            var editorHoldsIt = editorHolds.TryGetValue(p.Key, out var scope) && scope >= p.Value;
            return new PendingDefault(
                p.Key,
                p.Value,
                PermissionCatalog.Requires(p.Key).Where(r => !held.ContainsKey(r)).Order(StringComparer.Ordinal).ToList(),
                editorHoldsIt,
                (editorHoldsIt ? null : Refusal(p.Key, editorHoldsRole)) ?? SwitchesOn(p.Key, held, editorHolds),
                Unmet: null);
        }).ToList();
        return WithUnmetNeeds(read);
    }

    /// <summary>
    /// Marks each permission that needs one this editor cannot accept with it: a need the agency took from the role, so the default
    /// did not gain it, or one that is pending and refused, or itself waits for such a need.
    /// </summary>
    private static IReadOnlyList<PendingDefault> WithUnmetNeeds(List<PendingDefault> pending)
    {
        while (true)
        {
            var acceptable = pending.Where(p => p.CanAccept).Select(p => p.Permission).ToHashSet(StringComparer.Ordinal);
            var marked = pending.Select(p => p.CanAccept && p.Needs.Where(n => !acceptable.Contains(n)).ToList() is { Count: > 0 } unmet
                ? p with { Unmet = $"It needs {string.Join(" and ", unmet)}, which the role does not hold and you can't accept with it." }
                : p).ToList();
            if (marked.Count(p => p.CanAccept) == acceptable.Count)
                return marked;
            pending = marked;
        }
    }

    /// <summary>
    /// Why a permission the editor does not hold is outside the exception, in words that follow its name; null when it is inside.
    /// </summary>
    private static string? Refusal(string permission, bool editorHoldsRole)
    {
        if (HeldToGive(permission) is { } kind)
            return $"{kind} is given only by someone who holds it at the default's scope.";
        return editorHoldsRole
            ? "You hold this role, and nobody gives their own role a permission they don't hold."
            : null;
    }

    /// <summary>
    /// Why accepting <paramref name="permission"/> would give, besides itself, what the editor does not hold; null when it would
    /// not. A role stored before a release may keep a permission without what it now needs, which grants nothing (D34); accepting
    /// that need switches the kept one on. The default did not gain that one, so the exception does not cover it, whatever it is.
    /// </summary>
    private static string? SwitchesOn(
        string permission, IReadOnlyDictionary<string, PermissionScope> held, IReadOnlyDictionary<string, PermissionScope> editorHolds)
    {
        var woken = held
            .Where(g => PermissionCatalog.Requires(g.Key).Contains(permission)
                && !(editorHolds.TryGetValue(g.Key, out var own) && own >= g.Value))
            .Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        return woken.Count == 0
            ? null
            : $"It would switch on {string.Join(" and ", woken)}, which the role keeps without what it needs and only someone who holds it gives.";
    }

    /// <summary>What a permission outside the exception is, in words; null for one inside it.</summary>
    private static string? HeldToGive(string permission)
        => RolePermissions.RestrictedAccess.Contains(permission) ? "Restricted access"
            : ModuleCatalog.ForPermission(permission) switch
            {
                { Key: ModuleCatalog.Administration } => "A permission of the Administration module",
                { Key: ModuleCatalog.Audit } => "A permission of the Audit module",
                { } => null,
                // No module: a jurisdiction-level power or a name the code does not know, which no default holds.
                null => "This permission",
            };
}

/// <summary>A permission a role's default gained since the role was last saved, as <see cref="PendingDefaults"/> reads it for one editor.</summary>
/// <param name="Permission">The permission.</param>
/// <param name="Scope">The scope the default holds it at, which accepting gives.</param>
/// <param name="Needs">What it requires (D34) that the role does not hold: accepted only together with these, when they are pending too.</param>
/// <param name="HeldByEditor">Whether the editor holds it at least at <paramref name="Scope"/> (D37); when not, accepting it uses the exception.</param>
/// <param name="Refusal">Why this editor may not give it; null when they may.</param>
/// <param name="Unmet">Why it cannot be accepted though this editor may give it: it needs what cannot be accepted with it; null
/// when it does not.</param>
public sealed record PendingDefault(
    string Permission, PermissionScope Scope, IReadOnlyList<string> Needs, bool HeldByEditor, string? Refusal, string? Unmet)
{
    /// <summary>Whether this editor may accept it, together with what it <see cref="Needs"/>.</summary>
    public bool CanAccept => Refusal is null && Unmet is null;
}
