using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Who may give a user a role (roadmap 1.3, D27 and D37). Roles are held globally (an Identity role applies in every
/// agency the user belongs to) while what a role grants is each agency's own, so giving a role is a grant in each of the
/// user's agencies at once:
/// <list type="bullet">
/// <item>nobody changes their own roles (D27, fixed);</item>
/// <item>user administration reaches only the agencies where the caller holds <c>admin.users</c> by their roles
/// (<see cref="Reach"/>; the owner's ruling of 13 December, Q1, #702), not every agency they belong to;</item>
/// <item>a role, or an agency for a user who holds roles, is given only when, in every agency where it takes effect, the
/// assigner reaches that agency and their own roles grant there every permission the role grants there (D37, by
/// role, before module switches and unit limits, as <see cref="IAgencyRolePermissions.GrantedBy"/>). So an assigner who does
/// not reach one of the user's agencies cannot give them a role, until roles are assigned per agency (1.3R);</item>
/// <item>taking a role away is held to Q2's comparison (<see cref="HoldsMoreRoleTakenAway"/>; the owner's ruling of 13 December,
/// about 14:29, #705, which narrows D37's "removing a role is allowed"), and refused when it leaves an agency with no
/// administrator (<see cref="LastAdministratorRule"/>);</item>
/// <item>resetting a user's password or authenticator app, or changing their email, lets the caller act as them, so it is
/// refused unless the caller could give them every role they hold (<see cref="RefusesAccountTakeover"/>); deactivating or
/// deleting them is held to the same comparison (<see cref="HoldsMore"/>; the owner's ruling of 13 December, Q2), and so is
/// reactivating them (<see cref="HoldsMoreReactivated"/>; the ruling of about 14:29);</item>
/// <item>only the agency roles can be given, spelled exactly (<see cref="UnknownRoles"/>);</item>
/// <item>a user with no home agency (a jurisdiction admin) is managed by Super users only (<see cref="ManagedBySuperOnly"/>):
/// they belong to every agency they set up, so an agency's own administrator would otherwise share an agency with them.</item>
/// </list>
/// The platform administrator (Super), outside every agency, sets agencies up and is not limited by the grant rule.
/// Enforced for agency administrators by <c>UserRoleAssignment</c> (1.3 PR 7b: <c>SetUserRolesCommand</c>, and the create
/// and update requests of user administration through it), which also refuses any change of a demo account's roles while the
/// demo runs; the user service in the UI host keeps the agency, takeover and Super-only parts, and gives roles only for a
/// Super user (the Super pages' jurisdiction admins), a demo account's never while the demo runs.
/// </summary>
public static class UserRoleAssignmentRule
{
    public const string OwnRolesCode = "OwnRoles";
    public const string OwnRoles = "You can't change your own roles. Ask another administrator to change them.";

    public const string RoleNotHeldCode = "RoleNotHeld";

    public const string UnknownRoleCode = "UnknownRole";

    /// <summary>The access-audit action of a grant of restricted access the assigner does not hold (D27, Warn).</summary>
    public const string RestrictedAccessGivenAction = "RestrictedAccessGiven";

    public const string AuditUnavailableCode = "AuditUnavailable";

    /// <summary>
    /// The user service's code for a grant refused because an agency enforces the separation of user administration from
    /// restricted access (roadmap 1.3 PR 7c, <see cref="SeparationRules.UserAdminRestricted"/>).
    /// </summary>
    public const string SeparationOfDutiesCode = "SeparationOfDuties";

    public const string ManagedBySuperOnlyCode = "ManagedBySuperOnly";
    public const string ManagedBySuperOnly =
        "A user with no home agency (a jurisdiction admin) is managed by Super users only.";

    /// <summary>
    /// Deactivating or deleting a user whose roles grant more than the caller holds in that user's agencies (the owner's
    /// ruling of 13 December, Q2, #702): the comparison of <see cref="RefusesAccountTakeover"/>. Unlocking is not held to it.
    /// The code is also that of a role taken away from, or a reactivation of, such a user (the ruling of about 14:29, #705),
    /// each with its own message.
    /// </summary>
    public const string HoldsMoreCode = "HoldsMore";
    public const string HoldsMore =
        "This user's roles grant permissions you don't hold in their agencies, so you can't deactivate or delete their account. "
        + "Ask an administrator who holds them.";

    /// <summary>
    /// Taking a role away from a user whose roles grant more than the caller holds in that user's agencies (the owner's ruling
    /// of 13 December, about 14:29, #705): <see cref="HoldsMoreCode"/>, the comparison of <see cref="HoldsMore"/>, so Q2 is not
    /// side-stepped by taking away the role that holds more first, and a role taken away does not stop acting in an agency the
    /// caller does not reach. It narrows D37's "removing a role is allowed".
    /// </summary>
    public const string HoldsMoreRoleTakenAway =
        "This user's roles grant permissions you don't hold in their agencies, so you can't take a role away from them. "
        + "Ask an administrator who holds them.";

    /// <summary>
    /// Reactivating a user whose roles grant more than the caller holds in that user's agencies (the owner's ruling of 13
    /// December, about 14:29, #705): <see cref="HoldsMoreCode"/>, the comparison of <see cref="HoldsMore"/>.
    /// </summary>
    public const string HoldsMoreReactivated =
        "This user's roles grant permissions you don't hold in their agencies, so you can't reactivate their account. "
        + "Ask an administrator who holds them.";

    /// <summary>
    /// Deleting the narrative templates of somebody who has left, when their roles grant more than the caller holds in their
    /// agencies: <see cref="HoldsMoreCode"/>, the comparison of <see cref="HoldsMore"/>, as for deleting the account itself.
    /// </summary>
    public const string HoldsMoreTemplates =
        "This user's roles grant permissions you don't hold in their agencies, so you can't delete their narrative templates. "
        + "Ask an administrator who holds them.";

    public const string AccountTakeoverCode = "AccountTakeover";
    public const string AccountTakeover =
        "This user's roles grant permissions you don't hold in their agencies, so you can't reset their password or "
        + "authenticator app or change their email. Ask an administrator who holds them.";

    /// <summary>
    /// The agencies of <paramref name="caller"/> where the roles they hold there grant <c>admin.users</c> (as stored, before
    /// module switches and unit limits, as D37 reads "holds"): the agencies user administration reaches (the owner's ruling of
    /// 13 December, Q1, #702). None for a caller the store has no account for.
    /// </summary>
    public static IReadOnlySet<Guid> Reach(IAgencyRolePermissions roles, UserRoleAccount? caller) =>
        (caller?.Agencies ?? [])
            .Where(a => a != Guid.Empty && roles.GrantedBy(a, HeldIn(caller, a)).Contains(Permissions.AdminUsers))
            .ToHashSet();

    // The roles somebody holds in one agency (UserRoleAccount.RolesIn), read from the store for the check (never from their
    // sign-in); none for no account.
    private static Func<string, bool> HeldIn(UserRoleAccount? account, Guid agencyId) =>
        role => account?.IsInRole(agencyId, role) == true;

    /// <summary>The roles in <paramref name="roles"/> that are not agency roles (<see cref="RoleNames.Agency"/>, exact).</summary>
    public static IReadOnlyList<string> UnknownRoles(IEnumerable<string> roles) =>
        roles.Where(r => !RoleNames.Agency.Contains(r, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The refusal of the grants <paramref name="grants"/> (each a role and an agency where it would newly take effect),
    /// or null when the assigner may make every one of them.
    /// </summary>
    /// <param name="roles">Each agency's roles.</param>
    /// <param name="assigner">The assigner as stored; null, who holds nothing, when the store has no account for them.</param>
    /// <param name="assignerAgencies">The agencies the assigner reaches (<see cref="Reach"/>).</param>
    /// <param name="grants">Each role the user would newly hold in each agency.</param>
    public static string? Refusal(
        IAgencyRolePermissions roles,
        UserRoleAccount? assigner,
        IReadOnlySet<Guid> assignerAgencies,
        IEnumerable<(string Role, Guid AgencyId)> grants)
    {
        var (notIn, unheld) = Check(roles, assigner, assignerAgencies, grants);
        if (notIn.Count > 0)
            return $"This user also belongs to an agency where you don't manage users, so you can't give them {Roles(notIn)} there. "
                   + "Ask an administrator who manages users in all of their agencies.";
        if (unheld.Count > 0)
            return "You can only give a user a role whose permissions you hold yourself in each of their agencies. "
                   + string.Join(" ", unheld.Select(r => $"The {r.Key} role grants permissions you don't hold: {string.Join(", ", r.Value)}."));
        return null;
    }

    /// <summary>
    /// The restricted-access permissions (<see cref="RolePermissions.RestrictedAccess"/>) that <paramref name="grants"/> give
    /// and the assigner does not hold, or holds narrower (roadmap 1.3, PR 5: <c>restricted.juvenile at agency scope (you hold
    /// it at unit)</c>, as <see cref="RoleGrants.NotHeldBy"/> names them): allowed under D27's default mode, Warn, and logged by
    /// the caller.
    /// </summary>
    public static IReadOnlyList<string> RestrictedAccessGiven(
        IAgencyRolePermissions roles,
        UserRoleAccount? assigner,
        IEnumerable<(string Role, Guid AgencyId)> grants)
    {
        var given = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (role, agencyId) in grants.Distinct())
        {
            var assignerHolds = roles.ScopesGrantedBy(agencyId, HeldIn(assigner, agencyId));
            given.UnionWith(RoleGrants.NotHeldBy(
                roles.KeptGrantsFor(agencyId, role).Where(g => RolePermissions.RestrictedAccess.Contains(g.Key)), assignerHolds));
        }
        return given.ToList();
    }

    /// <summary>
    /// Whether resetting the sign-in of <paramref name="target"/> (their password, their authenticator app, or the email a
    /// reset goes to) is refused: it would let the caller act as them, so it is a grant of everything the roles they hold in each
    /// of their agencies grant there (D37), a retired role for what it keeps. Refused unless the caller reaches each of the
    /// user's agencies and their roles grant there every permission the user's roles grant there.
    /// </summary>
    public static bool RefusesAccountTakeover(
        IAgencyRolePermissions roles,
        UserRoleAccount? caller,
        IReadOnlySet<Guid> callerAgencies,
        UserRoleAccount target)
    {
        var (notIn, unheld) = Check(roles, caller, callerAgencies, HeldBy(target));
        return notIn.Count > 0 || unheld.Count > 0;
    }

    /// <summary>Each role <paramref name="account"/> holds, in each agency it belongs to where it holds it.</summary>
    public static IReadOnlyList<(string Role, Guid AgencyId)> HeldBy(UserRoleAccount account) =>
        account.Agencies.Where(a => a != Guid.Empty).Distinct()
            .SelectMany(agency => account.RolesIn(agency).Select(role => (role, agency)))
            .ToList();

    private static (SortedSet<string> NotIn, SortedDictionary<string, SortedSet<string>> Unheld) Check(
        IAgencyRolePermissions roles,
        UserRoleAccount? assigner,
        IReadOnlySet<Guid> assignerAgencies,
        IEnumerable<(string Role, Guid AgencyId)> grants)
    {
        var notIn = new SortedSet<string>(StringComparer.Ordinal);
        var unheld = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var held = new Dictionary<Guid, IReadOnlyDictionary<string, PermissionScope>>();

        foreach (var (role, agencyId) in grants.Distinct())
        {
            if (agencyId == Guid.Empty || !assignerAgencies.Contains(agencyId))
            {
                notIn.Add(role);
                continue;
            }

            // What the assigner's roles grant there, each at the widest scope they hold it (roadmap 1.3, PR 5): a role that reaches
            // further than the assigner, even only by scope, is a grant they cannot make (D37).
            if (!held.TryGetValue(agencyId, out var assignerHolds))
                held[agencyId] = assignerHolds = roles.ScopesGrantedBy(agencyId, HeldIn(assigner, agencyId));

            // A restricted-access permission (D27) the assigner lacks does not stop the grant: user administration and
            // restricted access are separate duties, so the administrator who gives a records clerk their role need not
            // hold what the role opens. D27's mode decides (Off, Warn, Enforce; default Warn; 1.3 PR 7c's
            // UserAdminRestrictedMode): Warn records the grant first, Enforce refuses it, both in UserRoleAssignment and
            // RestrictedAccessGivenAudit. Never for the assigner's own roles (D27, refused before this) nor outside the
            // assigner's agencies (above).
            // A retired role counts for what it keeps (roadmap 1.3R, R5): it grants nothing until reinstated, and a reinstatement
            // must not hand over what nobody who held it gave.
            foreach (var missingGrant in RoleGrants.NotHeldBy(
                         roles.KeptGrantsFor(agencyId, role).Where(g => !RolePermissions.RestrictedAccess.Contains(g.Key)), assignerHolds))
            {
                if (!unheld.TryGetValue(role, out var missing))
                    unheld[role] = missing = new SortedSet<string>(StringComparer.Ordinal);
                missing.Add(missingGrant);
            }
        }

        return (notIn, unheld);
    }

    private static string Roles(IReadOnlyCollection<string> names) =>
        names.Count == 1 ? $"the {names.First()} role" : $"the {string.Join(", ", names)} roles";
}
