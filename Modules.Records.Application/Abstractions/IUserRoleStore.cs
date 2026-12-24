namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The user-role writer of roadmap 1.3 PR 7b: a user's roles and agencies as the accounts store holds them, and the one
/// write of a person's roles by another person (<c>SetUserRolesCommand</c>, and the create and update requests of user
/// administration through it). Implemented over Identity in infrastructure, beside <see cref="IUserDirectory"/>, so the
/// application layer stays free of it. It decides nothing: the rules are <c>UserRoleAssignment</c>'s and
/// <c>LastAdministratorRule</c>'s.
/// </summary>
public interface IUserRoleStore
{
    /// <summary>The account as stored (its roles read now, not from anyone's sign-in), or null when there is none.</summary>
    Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every account of <paramref name="agencyId"/> that could be one of its administrators: whose home agency it is or
    /// who is a member, of the agency's own jurisdiction (a session works only in agencies of the account's jurisdiction),
    /// active or not. Unlike <see cref="IUserDirectory"/> it keeps the shared demo sign-in account, a lasting account; it
    /// leaves out a demo visitor's account (by its claim), which the demo removes when the visit ends. Empty for an agency
    /// that is not there.
    /// </summary>
    Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everyone who holds <paramref name="role"/> in <paramref name="agencyId"/> (roadmap 1.3R, R5): an account of the agency's
    /// jurisdiction whose home agency it is or who is a member, holding the role as a standing role, active or not, a demo
    /// visitor's account and the shared demo account included (unlike <see cref="GetAgencyAccountsAsync"/>). Retiring a role is
    /// refused while anyone does. The default reads <see cref="GetAgencyAccountsAsync"/>, for a store with no visitors and no
    /// names.
    /// </summary>
    async Task<IReadOnlyList<RoleHolder>> GetRoleHoldersAsync(Guid agencyId, string role, CancellationToken cancellationToken = default)
        => (await GetAgencyAccountsAsync(agencyId, cancellationToken))
            .Where(a => a.IsInRole(agencyId, role))
            .Select(a => new RoleHolder(a.UserId, null))
            .ToList();

    /// <summary>
    /// The accounts with no home agency, in every jurisdiction, active or not, with the agencies they are members of: a jurisdiction
    /// admin's (a member of each agency they set up), that of one who no longer is, and a Super user's. Only Super users manage them
    /// (1.3, D37), so only a request of Super's may ask: each comes with its name and e-mail address.
    /// </summary>
    Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes <paramref name="remove"/> away from the user and then gives <paramref name="add"/>, removals first, so a
    /// failure part-way never leaves a role the checks did not cover; then rotates the user's security stamp, last and even
    /// after a failure, so every session signed in before the change ends on its next check and carries no old roles (D37).
    /// Empty when it was done; otherwise what Identity refused, as code and text.
    /// </summary>
    Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default);
}

/// <summary>
/// One holder of a role (<see cref="IUserRoleStore.GetRoleHoldersAsync"/>): the account and its name, first and last; null
/// for an account with no name set, never its email, which only <c>admin.users</c> reads.
/// </summary>
public sealed record RoleHolder(Guid UserId, string? Name);

/// <summary>An account only Super users manage (<see cref="IUserRoleStore.GetAccountsWithoutHomeAgencyAsync"/>), as Super is shown it.</summary>
/// <param name="Jurisdiction">The name of its jurisdiction; null when it has none, or one that is gone.</param>
public sealed record AccountWithoutHomeAgency(UserRoleAccount Account, string Name, string Email, string? Jurisdiction);

/// <summary>A user's account as the role rules read it.</summary>
/// <param name="HomeAgencyId">Their home agency; <see cref="Guid.Empty"/> for a user with none (a jurisdiction admin, or Super).</param>
/// <param name="Roles">Their standing roles (Identity's), as stored: held in every agency they belong to.</param>
/// <param name="Agencies">Every agency they belong to: their home agency (when they have one) and their memberships.</param>
public sealed record UserRoleAccount(
    Guid UserId,
    Guid? JurisdictionId,
    Guid HomeAgencyId,
    bool IsActive,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> Agencies)
{
    /// <summary>
    /// The roles the account holds in <paramref name="agencyId"/>, one the agency retired included (roadmap 1.3R, R12): its
    /// standing roles in an agency it belongs to, and none in any other. With no agency (<see cref="Guid.Empty"/>) its standing
    /// roles, which a session that works in none goes by. The one statement of who holds a role where: what somebody may do
    /// (<see cref="IUserAgencyRoles"/>, which leaves out the retired ones) and the rules on giving and taking roles both answer
    /// from it.
    /// </summary>
    public IReadOnlyList<string> RolesIn(Guid agencyId) => agencyId == Guid.Empty || Agencies.Contains(agencyId) ? Roles : [];

    /// <summary>Whether <paramref name="role"/>, spelled exactly, is among <see cref="RolesIn"/> <paramref name="agencyId"/>.</summary>
    public bool IsInRole(Guid agencyId, string role) => RolesIn(agencyId).Contains(role, StringComparer.Ordinal);
}
