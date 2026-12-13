namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The users of an agency, read from the identity store (roadmap 1.3). Implemented in infrastructure over Identity, so
/// the application layer stays free of it. A user belongs to an agency through their primary agency or an agency
/// membership.
/// </summary>
public interface IUserDirectory
{
    /// <summary>
    /// The agency's users, active and inactive, ordered by name. Temporary public-demo visitor accounts and the shared demo sign-in account are left out, so an access review that must list every account needs an unfiltered read.
    /// </summary>
    Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>True when the user exists and belongs to the agency.</summary>
    Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default);
}

/// <summary>One user of the agency. <see cref="Roles"/> are their Identity roles, in <see cref="RoleNames.All"/> order.</summary>
/// <param name="DisplayName">Their first and last name; without one, their email, sign-in name or id instead.</param>
/// <param name="HasName">False when <paramref name="DisplayName"/> is not a name but that fallback, which may be an email.</param>
/// <param name="HasHomeAgency">
/// False for a user with no home agency of their own, a member of the agency only (a jurisdiction admin, roadmap 1.26), whom
/// only Super users manage (D37) and whom 1.3R's R14 does not count as the agency's administrator.
/// </param>
public sealed record AgencyUserDto(
    Guid UserId, string DisplayName, string? Email, bool IsActive, IReadOnlyList<string> Roles, bool HasName = true, bool HasHomeAgency = true);
