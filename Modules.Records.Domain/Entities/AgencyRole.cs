using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One agency's version of a role: the permissions its members hold in that agency (roadmap 1.3, migration
/// step 4). A role the agency has never changed has no row and holds the default bundle from code; a row whose
/// <see cref="Permissions"/> is null has been reset and follows the default again, including permissions later
/// added to it.
/// </summary>
/// <remarks>
/// The domain stores permission names as data and does not know the catalogue; the application layer checks
/// each name against it, and passes in the role's default so the change can be recorded against the set
/// that was in force.
/// </remarks>
public sealed class AgencyRole : AggregateRoot, IMultiTenant, IAgencyAudited
{
    /// <summary>Separates grants in <see cref="Permissions"/>. Names never contain it.</summary>
    public const char Separator = ' ';

    /// <summary>
    /// Separates a permission from its scope in a grant (roadmap 1.3, PR 5, D24): <c>incident.read@unit</c>. A grant without
    /// one is held at agency scope, so every row stored before scopes keeps meaning what it meant. The application layer
    /// knows the scopes; the domain only keeps one grant per permission.
    /// </summary>
    public const char ScopeSeparator = '@';

    /// <summary>The longest stored permission list; every permission in the catalogue fits several times over.</summary>
    public const int PermissionsMaxLength = 4000;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The role's name, which is also the Identity role users are assigned to.</summary>
    public string RoleName { get; private set; } = string.Empty;

    /// <summary>
    /// The grants the agency chose, sorted and space-separated: each a permission name, or a name and a scope
    /// (<see cref="ScopeSeparator"/>); null to follow the default.
    /// </summary>
    public string? Permissions { get; private set; }

    private AgencyRole() { } // EF

    private AgencyRole(Guid jurisdictionId, Guid agencyId, string roleName)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        RoleName = roleName;
    }

    /// <summary>The first change an agency makes to <paramref name="roleName"/>; until then it holds the default.</summary>
    public static AgencyRole Create(Guid jurisdictionId, Guid agencyId, string roleName)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("A role belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("A role belongs to an agency.", nameof(agencyId));
        if (string.IsNullOrWhiteSpace(roleName))
            throw new ArgumentException("A role has a name.", nameof(roleName));

        return new AgencyRole(jurisdictionId, agencyId, roleName.Trim());
    }

    /// <summary>True when the agency changed this role and it no longer follows the default.</summary>
    public bool IsCustomized => Permissions is not null;

    /// <summary>The grants the role holds (a permission, with its scope where narrower than agency), given the default it falls back to.</summary>
    public IReadOnlySet<string> EffectiveGrants(IReadOnlyCollection<string> defaults)
        => Permissions is null ? Normalize(defaults) : Parse(Permissions);

    /// <summary>The permissions the role holds, at whatever scope, given the default it falls back to.</summary>
    public IReadOnlySet<string> EffectivePermissions(IReadOnlyCollection<string> defaults)
        => EffectiveGrants(defaults).Select(PermissionOf).ToHashSet(StringComparer.Ordinal);

    /// <summary>The permission a grant is for, whatever its scope.</summary>
    public static string PermissionOf(string grant)
    {
        var at = grant.IndexOf(ScopeSeparator);
        return at < 0 ? grant : grant[..at];
    }

    /// <summary>
    /// Gives the role exactly <paramref name="permissions"/>: grants, each a permission name or a name and a scope. Choosing
    /// the default set, as a reset does, stores no list, so the role follows the default from then on. Records the grants
    /// added and removed (a scope changed is the old grant removed and the new one added); a choice that changes nothing
    /// records nothing. Refuses two grants of one permission.
    /// </summary>
    public void SetPermissions(IReadOnlyCollection<string> permissions, IReadOnlyCollection<string> defaults)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(defaults);

        var chosen = Normalize(permissions);
        var defaultSet = Normalize(defaults);
        var previous = EffectivePermissions(defaults);
        var wasCustomized = IsCustomized;

        var stored = chosen.SetEquals(defaultSet) ? null : Join(chosen);
        if (stored is not null && stored.Length > PermissionsMaxLength)
            throw new ArgumentException("Too many permissions for one role.", nameof(permissions));

        Permissions = stored;

        var added = chosen.Except(previous, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = previous.Except(chosen, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (added.Length == 0 && removed.Length == 0 && wasCustomized == IsCustomized)
            return;

        AddDomainEvent(new AgencyRolePermissionsChangedDomainEvent(
            Id, JurisdictionId, AgencyId, RoleName, added, removed, FollowsDefault: !IsCustomized));
    }

    private static HashSet<string> Normalize(IEnumerable<string> permissions)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var permission in permissions)
        {
            var name = permission?.Trim();
            if (string.IsNullOrEmpty(name) || name.Contains(Separator) || PermissionOf(name).Length == 0)
                throw new ArgumentException($"\"{permission}\" is not a permission name.", nameof(permissions));
            set.Add(name);
        }
        var twice = set.GroupBy(PermissionOf, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new ArgumentException($"\"{twice.Key}\" is granted twice: a role holds a permission at one scope.", nameof(permissions));
        return set;
    }

    private static HashSet<string> Parse(string stored)
        => new(stored.Split(Separator, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private static string Join(IEnumerable<string> permissions)
        => string.Join(Separator, permissions.Order(StringComparer.Ordinal));
}
