using System.Globalization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The roles a setting names (roadmap 1.3R, R16; <see cref="SettingDefinition.NamesRoles"/>): stored by key, separated by commas,
/// and chosen, given and shown by the names the agency gave them. A key says which role it is whatever the role is called, so a
/// rename never changes who a setting means.
/// </summary>
public static class NamedRoles
{
    /// <summary>The value of a setting that names no role; never read as a role's name in a list, and no role may be called it.</summary>
    internal const string None = "None";

    /// <summary>
    /// The key <paramref name="part"/> is, of any agency: a default role's in any letter case, or one shaped as a custom role's; null
    /// for any other text. Whether an agency has the role is <see cref="Refusal"/>'s.
    /// </summary>
    public static string? KeyOf(string part) =>
        RoleNames.Agency.FirstOrDefault(r => string.Equals(r, part, StringComparison.OrdinalIgnoreCase))
        ?? (AgencyRoleNames.IsCustomKey(part) ? part : null);

    /// <summary>
    /// <paramref name="value"/> with each role the agency calls by a name, case ignored, put as its key. What is a key already, or
    /// the name of no role of the agency, stays as it is, for the setting's own rules to judge. A role whose name holds a comma or a
    /// semicolon is named by its key.
    /// </summary>
    public static string Keyed(string value, IAgencyRolePermissions roles, Guid agencyId) =>
        Each(value, part => KeyOf(part) ?? KeyCalled(part, roles, agencyId) ?? part);

    /// <summary><paramref name="value"/> with each key that <paramref name="keys"/> holds put as what it holds there.</summary>
    internal static string Mapped(string value, IReadOnlyDictionary<string, string> keys) =>
        keys.Count == 0 ? value : Each(value, part => keys.GetValueOrDefault(part, part));

    /// <summary>
    /// <paramref name="value"/> less what may be the name an agency gave a role, which only the agency's roles can tell; null when
    /// nothing is left. A text that no agency calls any role by (<see cref="MayBeCalled"/>) stays, to be refused.
    /// </summary>
    internal static string? WithoutNames(string value)
    {
        var parts = Parts(value);
        var kept = parts.Where(p => KeyOf(p) is not null || !MayBeCalled(p)).ToList();
        return kept.Count == parts.Count ? value : kept.Count == 0 ? null : string.Join(",", kept);
    }

    /// <summary>
    /// <paramref name="value"/> without the custom roles this agency does not have, for a file from another agency; null where that
    /// leaves nothing.
    /// </summary>
    internal static string? KnownHere(string value, IAgencyRolePermissions roles, Guid agencyId)
    {
        var parts = Parts(value);
        var known = parts.Where(k => !AgencyRoleNames.IsCustomKey(k) || roles.HasRole(agencyId, k)).ToList();
        return known.Count == parts.Count ? value : known.Count == 0 ? null : string.Join(",", known);
    }

    /// <summary>The custom roles <paramref name="value"/> names that this agency does not have, which <see cref="KnownHere"/> leaves out.</summary>
    internal static IReadOnlyList<string> NotHere(string value, IAgencyRolePermissions roles, Guid agencyId) =>
        [.. Parts(value).Where(k => AgencyRoleNames.IsCustomKey(k) && !roles.HasRole(agencyId, k)).Distinct(StringComparer.Ordinal)];

    /// <summary>The agency's active roles to choose from (R12), each by key and labelled with its name.</summary>
    public static IReadOnlyList<SettingChoice> Choices(IAgencyRolePermissions roles, Guid agencyId) =>
        roles.ActiveRoles(agencyId).Select(key => new SettingChoice(key, InAList(roles.NameOf(agencyId, key)))).ToList();

    /// <summary>The keys <paramref name="values"/> name, of any agency.</summary>
    internal static IReadOnlySet<string> KeysIn(params string?[] values) =>
        values.OfType<string>().SelectMany(Parts).Select(KeyOf).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// A role's name as it reads among others: put in quotes as one role's name where it could pass for several roles, for none
    /// or for a key (<c>the role "Supervisor, Admin"</c>), so nobody approves a list that says less than it does. Any character but
    /// the plain ones of a name counts, since many draw what looks like a comma. A name holds no double quote (R4), so nothing in it
    /// can close them.
    /// </summary>
    public static string InAList(string name) =>
        !name.All(IsPlain) || AgencyRoleNames.IsCustomKey(name) || string.Equals(name, None, StringComparison.OrdinalIgnoreCase)
            ? $"the role \"{name}\"" : name;

    // Letters (not the modifier letters, some of which look like commas), digits, and the marks names are written with.
    private static bool IsPlain(char c) => c is ' ' or '-' or '\'' or '.' or '&' or '/' or '(' or ')'
        || char.GetUnicodeCategory(c) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber;

    /// <summary>
    /// <paramref name="value"/> as people read it: each role by its name. What is no role of the agency reads as
    /// <paramref name="namesElsewhere"/> has it, by key and ready to list, or as it is.
    /// </summary>
    public static string Shown(string value, IAgencyRolePermissions roles, Guid agencyId, IReadOnlyDictionary<string, string>? namesElsewhere = null) =>
        string.Join(", ", Parts(value).Select(p =>
            roles.HasRole(agencyId, p) ? InAList(roles.NameOf(agencyId, p)) : namesElsewhere?.GetValueOrDefault(p) ?? p));

    /// <summary>
    /// Why the agency cannot name one of <paramref name="keys"/> in a setting, or null when it can name them all: a role it does not
    /// have, or one it retired, which confers nothing until reinstated (R5).
    /// </summary>
    public static string? Refusal(IEnumerable<string> keys, IAgencyRolePermissions roles, Guid agencyId)
    {
        var named = keys.ToList();
        var unknown = named.Where(k => !roles.HasRole(agencyId, k)).ToList();
        if (unknown.Count > 0)
            return $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not one" : "are not")} of this agency's roles.";
        var retired = named.Where(roles.RetiredRoles(agencyId).Contains).Select(k => InAList(roles.NameOf(agencyId, k))).ToList();
        return retired.Count == 0
            ? null
            : $"{string.Join(", ", retired)} {(retired.Count == 1 ? "is" : "are")} retired in this agency. Reinstate the role on the Roles page first, or leave it out.";
    }

    // What some agency may call a role: a name R4 takes, or the code's name for a default role, which that role alone may have.
    private static bool MayBeCalled(string name) =>
        RoleNames.Agency.Any(r => string.Equals(RoleNames.DisplayName(r), name, StringComparison.OrdinalIgnoreCase))
        || AgencyRoleNames.NameRefusal(name, key: null, []) is null;

    // A name belongs to one role of the agency, retired ones included, and to no default role's key but its own (R4).
    private static string? KeyCalled(string name, IAgencyRolePermissions roles, Guid agencyId) =>
        string.Equals(name, None, StringComparison.OrdinalIgnoreCase)
            ? null
            : roles.ActiveRoles(agencyId).Concat(roles.RetiredRoles(agencyId))
                .FirstOrDefault(k => string.Equals(roles.NameOf(agencyId, k), name, StringComparison.OrdinalIgnoreCase));

    private static string Each(string value, Func<string, string> put)
    {
        var parts = Parts(value);
        return parts.Count == 0 ? value : string.Join(",", parts.Select(put));
    }

    private static List<string> Parts(string value) =>
        [.. value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
