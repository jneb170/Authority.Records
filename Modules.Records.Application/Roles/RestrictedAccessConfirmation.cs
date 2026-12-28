using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// Restricted access is confirmed in the request (roadmap 1.3R, R10). Of what a change widens, the permissions in
/// <see cref="RolePermissions.RestrictedAccess"/> and those of a module the agency limited to units need the caller to say
/// so (<c>confirmRestrictedAccess</c>); without it the change is refused (<see cref="ConfirmationRequiredException"/>), so an
/// API client cannot skip what the screen asks. The role writes, a role given for dates (<see cref="RoleAssignmentRequests"/>) and the structure
/// (<see cref="StructureConfirmation"/>) ask it. The configuration import has no such answer to give: its preview says on each row what importing it confirms, and the import
/// is of that preview (PR 3b).
/// </summary>
public static class RestrictedAccessConfirmation
{
    /// <summary>
    /// The permissions of <paramref name="widened"/> (a permission given, or held at a wider scope) that need the confirmation,
    /// in order: restricted access, or of a module <paramref name="agencyId"/> limited to units, itself or through a module it needs.
    /// </summary>
    /// <param name="modules">The agency's modules; without them no module counts as limited.</param>
    public static IReadOnlyList<string> Needed(
        IAgencyModules? modules, Guid agencyId, IEnumerable<KeyValuePair<string, PermissionScope>> widened)
        => widened.Select(g => g.Key)
            .Where(p => RolePermissions.RestrictedAccess.Contains(p) || (modules is not null && StructureConfirmation.IsLimited(modules, agencyId, p)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Refuses a change of <paramref name="agencyId"/> that opens <paramref name="needed"/> when there is any and
    /// <paramref name="confirmed"/> is false, saying why each restricted permission is kept apart; otherwise returns it (empty
    /// when nothing needed the confirmation), for the change's audit row.
    /// </summary>
    /// <exception cref="ConfirmationRequiredException">Something needs the confirmation, and the request did not carry it.</exception>
    public static async Task<IReadOnlyList<string>> RequireAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyList<string> needed, bool confirmed, CancellationToken cancellationToken)
        => needed.Count > 0 && !confirmed
            ? throw Refusal(needed, (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).State)
            : needed;

    /// <summary>The refusal of a change that opens <paramref name="needed"/>, worded for an agency in <paramref name="state"/>.</summary>
    internal static ConfirmationRequiredException Refusal(IReadOnlyList<string> needed, StateProfile state)
        => new(needed, needed.Where(RolePermissions.RestrictedAccess.Contains)
            .ToDictionary(p => p, p => RestrictedAccessTexts.Of(p, state).Text, StringComparer.Ordinal));
}
