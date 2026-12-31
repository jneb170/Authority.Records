namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The users of an agency, read from the identity store (roadmap 1.3). Implemented in infrastructure over Identity, so
/// the application layer stays free of it. A user belongs to an agency through their primary agency or an agency
/// membership.
/// </summary>
public interface IUserDirectory
{
    /// <summary>
    /// The agency's users, active and inactive, ordered by name. Temporary public-demo visitor accounts and the shared demo sign-in account are left out, whether or not the demo runs: visitor accounts by their claim, the shared account by its address (`Demo:LoginEmail`, or its default when unset). The access reads of roadmap 1.3 PR 7a (the directory, a permission's holders, effective access) are built on this read and leave them out too; a read that must list even those needs an unfiltered one.
    /// </summary>
    Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>True when the user exists and belongs to the agency.</summary>
    Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// One user of the agency. <see cref="Roles"/> are the roles they hold in it, as <see cref="IUserAgencyRoles.RolesOf(Guid, Guid)"/>
/// answers: none the agency retired, in the agency's order.
/// </summary>
/// <param name="DisplayName">Their first and last name as the account holds it; without one, their email, sign-in name or id instead.</param>
/// <param name="HasName">False when <paramref name="DisplayName"/> is no person's name: that fallback, or a name that is an email
/// (<see cref="Common.AccountNames.NameButNoEmail"/>). The officer, access-list and
/// letter signer pickers leave such an account out, and no officer of record or letter signer is named by it.</param>
/// <param name="HasHomeAgency">
/// False for a user with no home agency of their own, a member of the agency only (a jurisdiction admin, roadmap 1.26), whom
/// only Super users manage (D37) and whom 1.3R's R14 does not count as the agency's administrator.
/// </param>
/// <param name="JurisdictionId">
/// The account's jurisdiction; null when the source does not say. A session works only in agencies of the account's own
/// jurisdiction, so a member from another one (a membership only a Super user can give) cannot work in the agency.
/// </param>
/// <param name="Holdings">
/// Every way they hold an active role of the agency today or on a later day (<see cref="IUserAgencyRoles.HoldingsNowOrLater"/>): those of
/// today are <paramref name="Roles"/>. Null when the source does not say, for <see cref="HeldFromToday"/>.
/// </param>
public sealed record AgencyUserDto(
    Guid UserId, string DisplayName, string? Email, bool IsActive, IReadOnlyList<string> Roles, bool HasName = true, bool HasHomeAgency = true,
    Guid? JurisdictionId = null, IReadOnlyList<HeldRole>? Holdings = null)
{
    /// <summary>The ways they hold a role today or on a later day, with the days of each: <see cref="Roles"/>, standing, when the source gives no days.</summary>
    public IReadOnlyList<HeldRole> HeldFromToday => Holdings ?? [.. Roles.Select(HeldRole.Standing)];
}
