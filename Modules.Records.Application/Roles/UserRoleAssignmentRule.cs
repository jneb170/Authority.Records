using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Who may give a user a role (roadmap 1.3, D27 and D37). Roles are held globally (an Identity role applies in every
/// agency the user belongs to) while what a role grants is each agency's own, so giving a role is a grant in each of the
/// user's agencies at once:
/// <list type="bullet">
/// <item>nobody changes their own roles (D27, fixed);</item>
/// <item>a role, or an agency for a user who holds roles, is given only when, in every agency where it takes effect, the
/// assigner belongs to that agency and their own roles grant there every permission the role grants there (D37, by
/// role, before module switches and unit limits, as <see cref="IAgencyRolePermissions.GrantedBy"/>). So an assigner who is
/// not in one of the user's agencies cannot give them a role, until roles are assigned per agency (1.3 PR 7);</item>
/// <item>taking a role away is always allowed.</item>
/// </list>
/// The platform administrator (Super), outside every agency, sets agencies up and is not limited by the second rule.
/// Enforced by the user administration service (<c>UserManagementService</c> in the UI host), which no MediatR request
/// fronts yet; PR 7's <c>SetUserRolesCommand</c> takes this rule over.
/// </summary>
public static class UserRoleAssignmentRule
{
    public const string OwnRolesCode = "OwnRoles";
    public const string OwnRoles = "You can't change your own roles. Ask another administrator to change them.";

    public const string RoleNotHeldCode = "RoleNotHeld";

    /// <summary>
    /// The refusal of the grants <paramref name="grants"/> (each a role and an agency where it would newly take effect),
    /// or null when the assigner may make every one of them.
    /// </summary>
    /// <param name="roles">Each agency's roles.</param>
    /// <param name="assignerIsInRole">The assigner's roles.</param>
    /// <param name="assignerAgencies">The agencies the assigner belongs to.</param>
    /// <param name="grants">Each role the user would newly hold in each agency.</param>
    public static string? Refusal(
        IAgencyRolePermissions roles,
        Func<string, bool> assignerIsInRole,
        IReadOnlySet<Guid> assignerAgencies,
        IEnumerable<(string Role, Guid AgencyId)> grants)
    {
        var notIn = new SortedSet<string>(StringComparer.Ordinal);
        var unheld = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var held = new Dictionary<Guid, IReadOnlySet<string>>();

        foreach (var (role, agencyId) in grants.Distinct())
        {
            if (agencyId == Guid.Empty || !assignerAgencies.Contains(agencyId))
            {
                notIn.Add(role);
                continue;
            }

            if (!held.TryGetValue(agencyId, out var assignerHolds))
                held[agencyId] = assignerHolds = roles.GrantedBy(agencyId, assignerIsInRole);

            foreach (var permission in roles.For(agencyId, role).Where(p => !assignerHolds.Contains(p)))
            {
                if (!unheld.TryGetValue(role, out var missing))
                    unheld[role] = missing = new SortedSet<string>(StringComparer.Ordinal);
                missing.Add(permission);
            }
        }

        if (notIn.Count > 0)
            return $"This user also belongs to an agency you are not in, so you can't give them {Roles(notIn)} there. "
                   + "Ask an administrator of each of their agencies.";
        if (unheld.Count > 0)
            return "You can only give a user a role whose permissions you hold yourself in each of their agencies. "
                   + string.Join(" ", unheld.Select(r => $"The {r.Key} role grants permissions you don't hold: {string.Join(", ", r.Value)}."));
        return null;
    }

    private static string Roles(IReadOnlyCollection<string> names) =>
        names.Count == 1 ? $"the {names.First()} role" : $"the {string.Join(", ", names)} roles";
}
