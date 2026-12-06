namespace Modules.Records.Application.Abstractions;

/// <summary>
/// How far a role's grant of a permission reaches (roadmap 1.3, PR 5, D23): its own records, those it is assigned to, its
/// unit's, its division's, or the whole agency's. Ordered: a grant at one scope covers every narrower one, and a user's scope
/// for a permission is the widest among their roles.
/// </summary>
/// <remarks>
/// Unit and division scope apply only once the agency sets <c>OrganizationScope</c> to <c>Units</c> (D8); until then they
/// reach as far as agency scope. What each covers, record by record, is in "Scopes (PR 5)" of
/// <c>Documents/specs/1.3-permissions-remaining.md</c>.
/// </remarks>
public enum PermissionScope
{
    /// <summary>The records the user wrote (their author grant).</summary>
    Own = 1,

    /// <summary>Own, and the records the user is assigned to: the case's investigator or an open task's assignee.</summary>
    Assigned = 2,

    /// <summary>Assigned, and the records owned by the user's units and the units beneath them, or by no unit.</summary>
    Unit = 3,

    /// <summary>Assigned, and the records owned by the user's divisions and everything beneath them, or by no unit.</summary>
    Division = 4,

    /// <summary>Every record of the agency. A permission stored without a scope is held at agency scope (D24).</summary>
    Agency = 5,
}

/// <summary>
/// The grant format and which permissions take which scope (roadmap 1.3, PR 5). A role's grant is stored as the permission
/// name (agency scope) or <c>permission@scope</c> in <c>AgencyRole.Permissions</c> (D24), so every row stored before scopes
/// keeps meaning exactly what it meant: agency scope, today's access.
/// </summary>
public static class PermissionScopes
{
    /// <summary>Separates a permission from its scope in a stored grant: <c>incident.read@unit</c>.</summary>
    public const char Separator = '@';

    /// <summary>The scopes, widest last, by the names grants and the API use.</summary>
    public static readonly IReadOnlyList<PermissionScope> All =
        [PermissionScope.Own, PermissionScope.Assigned, PermissionScope.Unit, PermissionScope.Division, PermissionScope.Agency];

    /// <summary>
    /// The modules whose permissions concern the agency's own records, the only ones a scope can narrow (D25): incidents,
    /// arrests, citations, cases, what hangs off any record, and restricted records. The shared indices, reference data,
    /// administration and the rest are agency-wide only.
    /// </summary>
    private static readonly HashSet<string> ScopableModules = new(StringComparer.Ordinal)
    {
        ModuleCatalog.Incidents, ModuleCatalog.Arrests, ModuleCatalog.Citations, ModuleCatalog.Cases,
        ModuleCatalog.Records, ModuleCatalog.Restricted,
    };

    /// <summary>
    /// The permissions every narrower scope is enforced for (PR 5, first part): reading incidents, arrests, citations and
    /// cases, which join the visibility rule. The restricted-access permissions take unit and division scope
    /// (<see cref="RestrictedByUnit"/>, second part). A narrower scope on any other scopable permission is refused until the
    /// check that enforces it lands (PR 5's third part), so no role can be given a limit nothing applies.
    /// </summary>
    private static readonly HashSet<string> EnforcedNarrower = new(StringComparer.Ordinal)
    {
        Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.CaseRead,
    };

    /// <summary>
    /// The restricted-access permissions (PR 5, second part), which take unit and division scope: a holder qualifies for the
    /// category on the records their unit or division subtree owns, or no unit owns (D9). Not own or assigned: those cover
    /// only records the user wrote or is assigned to, which their part in the record lets them see already (D21), so such a
    /// grant would read as access while giving none.
    /// </summary>
    private static readonly HashSet<string> RestrictedByUnit = new(StringComparer.Ordinal)
    {
        Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive, Permissions.RestrictedInternal,
    };

    private static readonly IReadOnlyList<PermissionScope> UnitDivisionAgency =
        [PermissionScope.Unit, PermissionScope.Division, PermissionScope.Agency];

    /// <summary>The name of <paramref name="scope"/> in a grant and in the API: <c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c>, <c>agency</c>.</summary>
    public static string NameOf(PermissionScope scope) => scope switch
    {
        PermissionScope.Own => "own",
        PermissionScope.Assigned => "assigned",
        PermissionScope.Unit => "unit",
        PermissionScope.Division => "division",
        PermissionScope.Agency => "agency",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Not a scope."),
    };

    /// <summary>The scope named <paramref name="name"/> (any letter case, surrounding spaces ignored).</summary>
    public static bool TryParse(string? name, out PermissionScope scope)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(NameOf(candidate), name?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                scope = candidate;
                return true;
            }
        }
        scope = default;
        return false;
    }

    /// <summary>True when a scope narrower than agency means something for <paramref name="permission"/> (D25).</summary>
    public static bool IsScopable(string permission)
        => ModuleCatalog.ForPermission(permission) is { } module && ScopableModules.Contains(module.Key);

    /// <summary>The scopes a role may hold <paramref name="permission"/> at now, narrowest first; agency alone for most.</summary>
    public static IReadOnlyList<PermissionScope> AllowedFor(string permission)
        => EnforcedNarrower.Contains(permission) ? All
            : RestrictedByUnit.Contains(permission) ? UnitDivisionAgency
            : [PermissionScope.Agency];

    /// <summary>
    /// Why a role may not hold <paramref name="permission"/> at <paramref name="scope"/>, in words for the administrator;
    /// null when it may.
    /// </summary>
    public static string? Refusal(string permission, PermissionScope scope)
    {
        if (AllowedFor(permission).Contains(scope))
            return null;
        if (RestrictedByUnit.Contains(permission))
            return $"\"{permission}\" is held at unit, division or agency scope: at {NameOf(scope)} scope it would add nothing to "
                   + "the sight of a record its user has through their part in it.";
        return IsScopable(permission)
            ? $"\"{permission}\" can only be held agency-wide for now: a narrower scope on it is not enforced yet."
            : $"\"{permission}\" is not about the agency's own records, so it is held agency-wide only.";
    }

    /// <summary>The stored grant for <paramref name="permission"/> at <paramref name="scope"/>: the name alone at agency scope.</summary>
    public static string Grant(string permission, PermissionScope scope)
        => scope == PermissionScope.Agency ? permission : $"{permission}{Separator}{NameOf(scope)}";

    /// <summary>
    /// Reads a stored grant: the permission name, and its scope (agency when none is written). False for a grant whose scope
    /// is not one of <see cref="All"/>; the caller then treats the grant as not held, which fails closed.
    /// </summary>
    public static bool TryReadGrant(string grant, out string permission, out PermissionScope scope)
    {
        var at = grant.IndexOf(Separator);
        if (at < 0)
        {
            permission = grant;
            scope = PermissionScope.Agency;
            return true;
        }
        permission = grant[..at];
        return TryParse(grant[(at + 1)..], out scope);
    }

    /// <summary>The permission a stored grant is for, whatever its scope.</summary>
    public static string PermissionOf(string grant)
    {
        var at = grant.IndexOf(Separator);
        return at < 0 ? grant : grant[..at];
    }

    /// <summary>
    /// Stored grants as permission and scope, the widest where one permission is written twice (which the domain refuses to
    /// store). A grant whose scope cannot be read is left out, as a permission that does not exist is.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionScope> Read(IEnumerable<string> grants)
    {
        var result = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            if (!TryReadGrant(grant, out var permission, out var scope))
                continue;
            if (!result.TryGetValue(permission, out var held) || scope > held)
                result[permission] = scope;
        }
        return result;
    }

    /// <summary>The stored grants for <paramref name="grants"/>, one per permission.</summary>
    public static IReadOnlyList<string> Write(IReadOnlyDictionary<string, PermissionScope> grants)
        => grants.Select(g => Grant(g.Key, g.Value)).Order(StringComparer.Ordinal).ToArray();
}
