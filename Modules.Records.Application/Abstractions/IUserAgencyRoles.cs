namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Which roles a user holds in an agency (roadmap 1.3R, R12): the only answer to "which roles here today", for the signed-in
/// user and for anyone else. Every check that asks what a user may do in an agency asks it, never the claims of their sign-in,
/// so a role taken away stops at the next check and not at the next sign-in. A jurisdiction-level power is the exception: it
/// stays with the sign-in's own roles and home agency (<see cref="RolePermissions.IsGrantedInJurisdiction"/>).
/// </summary>
/// <remarks>
/// Synchronous because the request guard, page policies and render-time button checks are. The accounts are read once and
/// cached, and every save of an account, its roles or its agencies drops what was read of it (R15). A rule on giving or taking
/// a role away reads the account itself instead (<see cref="IUserRoleStore"/>, <see cref="UserRoleAccount.RolesIn"/>): it must
/// see it as it is stored now, retired roles included.
/// </remarks>
public interface IUserAgencyRoles
{
    /// <summary>
    /// The keys of the roles <paramref name="userId"/> holds in <paramref name="agencyId"/> today: their standing roles that are
    /// active roles of the agency, in <see cref="IAgencyRolePermissions.ActiveRoles"/> order, after <see cref="RoleNames.Super"/>
    /// for an account that holds it. None for a user who does not belong to the agency, and none for an unknown one. With no
    /// agency (<see cref="Guid.Empty"/>: a Super user, a jurisdiction administrator before their first agency, a session that may
    /// work in none) their standing roles, as stored. Whether the account is active is for the caller to ask.
    /// </summary>
    IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId);

    /// <summary>
    /// As <see cref="RolesOf(Guid, Guid)"/>, on the agency-local date <paramref name="on"/>. Standing roles have no dates, so
    /// every date has today's answer until roadmap 1.3R PR 5b, whose assignments start and end.
    /// </summary>
    IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId, DateOnly on);

    /// <summary>As <see cref="RolesOf(Guid, Guid)"/> for each of <paramref name="userIds"/>, read together: for a list of people.</summary>
    IReadOnlyDictionary<Guid, IReadOnlyList<string>> RolesOf(Guid agencyId, IReadOnlyCollection<Guid> userIds);
}

/// <summary>For a host with no accounts: nobody holds a role anywhere.</summary>
internal sealed class NoUserAgencyRoles : IUserAgencyRoles
{
    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId) => [];

    public IReadOnlyList<string> RolesOf(Guid agencyId, Guid userId, DateOnly on) => [];

    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> RolesOf(Guid agencyId, IReadOnlyCollection<Guid> userIds)
        => userIds.Distinct().ToDictionary(id => id, _ => (IReadOnlyList<string>)[]);
}
