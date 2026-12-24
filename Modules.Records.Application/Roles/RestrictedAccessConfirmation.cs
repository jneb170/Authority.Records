using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Restricted access is confirmed in the request (roadmap 1.3R, R10). Of what a change widens, the permissions in
/// <see cref="RolePermissions.RestrictedAccess"/> and those of a module the agency limited to units need the caller to say
/// so (<c>confirmRestrictedAccess</c>); without it the change is refused (<see cref="ConfirmationRequiredException"/>), so an
/// API client cannot skip what the screen asks. The role writes and the structure (<see cref="StructureConfirmation"/>) ask
/// it; the import (PR 3b) and role assignments (PR 5b) will ask it through this as well.
/// </summary>
public static class RestrictedAccessConfirmation
{
    /// <summary>
    /// The permissions of <paramref name="widened"/> (a permission given, or held at a wider scope) that need the confirmation,
    /// in order: restricted access, or of a module <paramref name="agencyId"/> limited to units, itself or through a module it needs.
    /// </summary>
    public static IReadOnlyList<string> Needed(
        IAgencyModules modules, Guid agencyId, IEnumerable<KeyValuePair<string, PermissionScope>> widened)
        => widened.Select(g => g.Key)
            .Where(p => RolePermissions.RestrictedAccess.Contains(p) || StructureConfirmation.IsLimited(modules, agencyId, p))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Refuses <paramref name="widened"/> when any of it needs the confirmation and <paramref name="confirmed"/> is false;
    /// otherwise returns what was confirmed (empty when nothing needed it), which the change's audit row names.
    /// </summary>
    /// <exception cref="ConfirmationRequiredException">Something needs the confirmation, and the request did not carry it.</exception>
    public static IReadOnlyList<string> Require(
        IAgencyModules modules, Guid agencyId, IEnumerable<KeyValuePair<string, PermissionScope>> widened, bool confirmed)
        => Require(Needed(modules, agencyId, widened), confirmed);

    /// <summary>
    /// Refuses a change that opens <paramref name="needed"/> when there is any and <paramref name="confirmed"/> is false;
    /// otherwise returns it, for the change's audit row.
    /// </summary>
    /// <exception cref="ConfirmationRequiredException">Something needs the confirmation, and the request did not carry it.</exception>
    public static IReadOnlyList<string> Require(IReadOnlyList<string> needed, bool confirmed)
        => needed.Count > 0 && !confirmed ? throw new ConfirmationRequiredException(needed) : needed;
}
