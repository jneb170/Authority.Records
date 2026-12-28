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
    /// Those of <paramref name="userIds"/> that are there, in no order, each as <see cref="FindAsync"/> reads it. The accounts store reads
    /// them together, whatever their number; the default asks one by one, for a store with few.
    /// </summary>
    async Task<IReadOnlyList<UserRoleAccount>> FindManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var found = new List<UserRoleAccount>();
        foreach (var userId in userIds.Distinct())
        {
            if (await FindAsync(userId, cancellationToken) is { } account)
                found.Add(account);
        }
        return found;
    }

    /// <summary>
    /// Every account of <paramref name="agencyId"/> that could be one of its administrators: whose home agency it is or
    /// who is a member, of the agency's own jurisdiction (a session works only in agencies of the account's jurisdiction),
    /// active or not. Unlike <see cref="IUserDirectory"/> it keeps the shared demo sign-in account, a lasting account; it
    /// leaves out a demo visitor's account (by its claim), which the demo removes when the visit ends. Empty for an agency
    /// that is not there.
    /// </summary>
    Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everyone who holds <paramref name="role"/> in <paramref name="agencyId"/> on <paramref name="from"/> or any later day
    /// (roadmap 1.3R, R5): an account of the agency's jurisdiction whose home agency it is or who is a member, holding the role as
    /// a standing role or by an assignment, active or not, a demo visitor's account and the shared demo account included (unlike
    /// <see cref="GetAgencyAccountsAsync"/>). Retiring a role is refused while anyone does. The default reads
    /// <see cref="GetAgencyAccountsAsync"/>, for a store with no visitors and no names.
    /// </summary>
    async Task<IReadOnlyList<RoleHolder>> GetRoleHoldersAsync(
        Guid agencyId, string role, DateOnly from, CancellationToken cancellationToken = default)
        => (await GetAgencyAccountsAsync(agencyId, cancellationToken))
            .Where(a => a.RolesFrom(agencyId, from).Contains(role, StringComparer.Ordinal))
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
/// <param name="Roles">Their standing roles (Identity's), as stored: held in every agency they belong to, on every day.</param>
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
    /// The roles assigned to them in one agency for dates (roadmap 1.3R PR 5b, R11): past ones too, but none that was cancelled or
    /// revoked, which grants nothing.
    /// </summary>
    public IReadOnlyList<AssignedRole> Assignments { get; init; } = [];

    /// <summary>
    /// The roles the account holds in <paramref name="agencyId"/> on the agency-local day <paramref name="on"/>, one the agency
    /// retired included (roadmap 1.3R, R12): in an agency it belongs to, its standing roles and those assigned to it there that
    /// day; none in any other. With no agency (<see cref="Guid.Empty"/>) its standing roles, which a session that works in none
    /// goes by. The one statement of who holds a role where: what somebody may do (<see cref="IUserAgencyRoles"/>, which leaves
    /// out the retired ones) and the rules on giving and taking roles both answer from it. Always for a day: there is no way to
    /// ask that forgets the dates.
    /// </summary>
    public IReadOnlyList<string> RolesIn(Guid agencyId, DateOnly on) => Held(agencyId, a => a.Covers(on));

    /// <summary>
    /// The roles the account holds in <paramref name="agencyId"/> on <paramref name="from"/> or on any later day: what somebody
    /// who can act as them gets in time (R13), and what keeps a role from being retired (R5).
    /// </summary>
    public IReadOnlyList<string> RolesFrom(Guid agencyId, DateOnly from) => Held(agencyId, a => a.LastsUntil(from));

    /// <summary>
    /// The roles the account holds in <paramref name="agencyId"/> on every day from <paramref name="from"/> to
    /// <paramref name="to"/>, for good when that is null: what it can give for those days (R13).
    /// </summary>
    public IReadOnlyList<string> RolesThroughout(Guid agencyId, DateOnly from, DateOnly? to)
    {
        var days = ChangesIn(agencyId, from, to);
        return RolesIn(agencyId, from).Where(role => days.All(day => IsInRole(agencyId, role, day))).ToList();
    }

    /// <summary>
    /// Every way the account holds a role in <paramref name="agencyId"/> on <paramref name="from"/> or any later day, with its days:
    /// its standing roles, then what is assigned to it there, by role and then day. A role held both ways is there twice. None in an
    /// agency it does not belong to; for a list of who holds what, for how long (1.3 PR 7's reviews).
    /// </summary>
    public IReadOnlyList<HeldRole> HoldingsFrom(Guid agencyId, DateOnly from)
    {
        if (agencyId == Guid.Empty)
            return [.. Roles.Select(HeldRole.Standing)];
        return !Agencies.Contains(agencyId)
            ? []
            : [
                .. Roles.Select(HeldRole.Standing),
                .. Assignments.Where(a => a.AgencyId == agencyId && a.LastsUntil(from))
                    .OrderBy(a => a.Role, StringComparer.Ordinal).ThenBy(a => a.StartsOn)
                    .Select(a => new HeldRole(a.Role, a.StartsOn, a.EndsOn)),
            ];
    }

    /// <summary>
    /// <paramref name="from"/>, and each later day up to <paramref name="to"/> (for good when null) on which the roles the account
    /// holds in <paramref name="agencyId"/> may change: an assignment there starts, or ended the day before. A rule that holds on
    /// each of these holds on every day between them.
    /// </summary>
    public IReadOnlyList<DateOnly> ChangesIn(Guid agencyId, DateOnly from, DateOnly? to) =>
        Assignments.Where(a => a.AgencyId == agencyId)
            .SelectMany(a => a.EndsOn is { } last && last < DateOnly.MaxValue ? new[] { a.StartsOn, last.AddDays(1) } : [a.StartsOn])
            .Where(day => day > from && (to is null || day <= to))
            .Append(from)
            .Distinct()
            .Order()
            .ToList();

    /// <summary>Whether <paramref name="role"/>, spelled exactly, is among <see cref="RolesIn"/> <paramref name="agencyId"/> on <paramref name="on"/>.</summary>
    public bool IsInRole(Guid agencyId, string role, DateOnly on) => RolesIn(agencyId, on).Contains(role, StringComparer.Ordinal);

    private IReadOnlyList<string> Held(Guid agencyId, Func<AssignedRole, bool> counts)
    {
        if (agencyId == Guid.Empty)
            return Roles;
        if (!Agencies.Contains(agencyId))
            return [];
        // By name after the standing ones, so the order never depends on the query.
        var assigned = Assignments.Where(a => a.AgencyId == agencyId && counts(a)).Select(a => a.Role)
            .Except(Roles, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return assigned.Count == 0 ? Roles : [.. Roles, .. assigned];
    }
}

/// <summary>
/// A role assigned to somebody in one agency from <paramref name="StartsOn"/> to <paramref name="EndsOn"/>, its last day, for good
/// when null (roadmap 1.3R, R11): agency-local days.
/// </summary>
public sealed record AssignedRole(Guid AgencyId, string Role, DateOnly StartsOn, DateOnly? EndsOn)
{
    /// <summary>Whether <paramref name="day"/> is one of its days.</summary>
    public bool Covers(DateOnly day) => StartsOn <= day && LastsUntil(day);

    /// <summary>Whether it has not ended before <paramref name="day"/>: that day or a later one is one of its days.</summary>
    public bool LastsUntil(DateOnly day) => EndsOn is null || EndsOn >= day;
}

/// <summary>
/// One way somebody holds a role in an agency: as a standing role, with no <paramref name="StartsOn"/>, on every day; or assigned from
/// <paramref name="StartsOn"/> to <paramref name="EndsOn"/>, its last day, for good when null. Agency-local days.
/// </summary>
public sealed record HeldRole(string Role, DateOnly? StartsOn, DateOnly? EndsOn)
{
    /// <summary>Held as a standing role.</summary>
    public static HeldRole Standing(string role) => new(role, null, null);

    /// <summary>Whether <paramref name="day"/> is one of its days.</summary>
    public bool Covers(DateOnly day) => (StartsOn is null || StartsOn <= day) && (EndsOn is null || day <= EndsOn);

    /// <summary>Whether it starts after <paramref name="day"/>.</summary>
    public bool StartsAfter(DateOnly day) => StartsOn > day;
}
