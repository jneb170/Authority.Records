using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Reads and checks <see cref="ConfigurationKeys.RoleOrder"/> (roadmap 3.11, D21): the agency's roles from the highest-ranked
/// down, which decides whose settings somebody with several roles gets. It decides nothing about access. No permission check
/// reads it (<c>SettingsTableAccessTests</c>), and it never stops a role from being retired.
/// </summary>
public static class RoleOrder
{
    /// <summary>The order of an agency that chose none: the code's roles in the order the Roles page lists them.</summary>
    public static string DefaultValue => Write(RoleNames.Agency);

    /// <summary>The keys as they are stored, in the order given; one named twice stays twice, for <see cref="Problem"/> to refuse.</summary>
    public static string Canonical(string value) => Write(Keys(value));

    /// <summary>Why the text is no order of roles, or null when it is one. Whether the agency has the custom ones is <see cref="Unknown"/>'s.</summary>
    public static string? Problem(string value)
    {
        var keys = Keys(value);
        if (keys.Count == 0)
            return "RoleOrder: name at least one role.";
        if (keys.FirstOrDefault(k => !AgencyRoleNames.IsRoleKey(k)) is { } wrong)
            return $"RoleOrder: \"{wrong}\" is not a role's key.";
        return keys.GroupBy(k => k, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice
            ? $"RoleOrder: {twice.Key} is named twice. Name each role once."
            : null;
    }

    /// <summary>The keys that are no role of this agency's. A retired role is one: it keeps its place for when it is reinstated.</summary>
    public static IReadOnlyList<string> Unknown(string value, IAgencyRolePermissions roles, Guid agencyId) =>
        Keys(value).Where(k => !roles.HasRole(agencyId, k)).ToList();

    /// <summary>
    /// The order without the custom roles this agency does not have, for a file from another agency; null where that leaves
    /// nothing.
    /// </summary>
    public static string? KnownHere(string value, IAgencyRolePermissions roles, Guid agencyId)
    {
        var known = Keys(value).Where(k => !AgencyRoleNames.IsCustomKey(k) || roles.HasRole(agencyId, k)).ToList();
        return known.Count == 0 ? null : Write(known);
    }

    /// <summary>
    /// The agency's active roles, highest-ranked first: those <paramref name="order"/> names, in its order, then the rest in the
    /// order of <paramref name="active"/> (the default roles as the code lists them, then the custom ones as they were created).
    /// A retired role it names is not active, so it is not here.
    /// </summary>
    public static IReadOnlyList<string> Rank(string? order, IReadOnlyList<string> active)
    {
        var named = Keys(order ?? DefaultValue);
        return [.. named.Where(active.Contains).Distinct(StringComparer.Ordinal), .. active.Where(r => !named.Contains(r))];
    }

    /// <summary>
    /// The order cut to <paramref name="maxLength"/> characters by leaving out roles at its end that rank there unnamed, as
    /// <see cref="Rank"/> places them; null where one that has to be named would go.
    /// </summary>
    /// <param name="standard">The agency's roles as they rank with no order.</param>
    public static string? Shortened(string order, IReadOnlyList<string> standard, int maxLength)
    {
        var keys = Keys(order);
        var ranked = Rank(order, standard);
        for (var named = keys.Count; named > 0; named--)
        {
            var shorter = Write(keys.Take(named));
            if (!Rank(shorter, standard).SequenceEqual(ranked))
                return null;
            if (shorter.Length <= maxLength)
                return shorter;
        }
        return null;
    }

    private static string Write(IEnumerable<string> keys) => string.Join(",", keys);

    private static List<string> Keys(string value) =>
        [.. value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
