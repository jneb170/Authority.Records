using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// What an account's roles give in an agency on a day, with changes of the roles themselves taken before or after them: the one
/// reading of the rules that ask it of many people and days (<see cref="SeparationOfDuties"/>, <see cref="LastAdministratorRule"/>).
/// </summary>
internal static class HeldPermissions
{
    public static readonly IReadOnlyDictionary<string, RolePermissionChange> NoChanges = new Dictionary<string, RolePermissionChange>();

    /// <summary>
    /// The permissions of every role <paramref name="account"/> holds in <paramref name="agencyId"/> on <paramref name="day"/>, standing or
    /// assigned for the day, default or the agency's own: a role among <paramref name="changes"/> as the change says, before it or
    /// after (one reinstated is retired until then), every other as the agency holds it now (a retired one, or a key it does not
    /// have, holds nothing). Not Super's: the rules are about an agency's permissions. As the roles are stored, before module
    /// switches and unit limits.
    /// </summary>
    public static IReadOnlySet<string> On(
        IAgencyRolePermissions roles, Guid agencyId, UserRoleAccount account, DateOnly day,
        IReadOnlyDictionary<string, RolePermissionChange> changes, bool after) =>
        account.RolesIn(agencyId, day).Where(r => r != RoleNames.Super)
            .SelectMany(r => changes.TryGetValue(r, out var change) ? (after ? change.After : change.Before) : roles.For(agencyId, r))
            .ToHashSet(StringComparer.Ordinal);
}
