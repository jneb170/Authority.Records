using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// A role's save from permission names alone, for a test the scopes do not matter to: each permission at the scope the role's
/// default holds it at, agency-wide where it does not, and restricted access confirmed (roadmap 1.3R, R10).
/// </summary>
internal static class RoleSaves
{
    public static SetAgencyRoleGrantsCommand Of(string role, IEnumerable<string> permissions, long expectedVersion)
    {
        var defaults = RoleGrants.Defaults(role);
        return new(role,
            [.. permissions.Select(p => new RoleGrantInput(p, PermissionScopes.NameOf(defaults.GetValueOrDefault(p, PermissionScope.Agency))))],
            expectedVersion, ConfirmRestrictedAccess: true);
    }
}
