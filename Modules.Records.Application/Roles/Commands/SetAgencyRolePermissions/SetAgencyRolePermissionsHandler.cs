using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

/// <summary>
/// The Roles page's save (roadmap 1.3), which chooses permissions without scopes. A permission the role already holds keeps
/// the scope it holds it at (PR 5), so saving the page never widens a narrower grant made through the API; a permission it
/// adds is held agency-wide. Choosing exactly the role's default permissions resets it to its default, scopes included, as
/// the page's "Use the default" means. The editor's grants are checked by <see cref="AgencyRoleWriter"/> (D37).
/// </summary>
public sealed class SetAgencyRolePermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    ICurrentUserContext currentUser) : IRequestHandler<SetAgencyRolePermissionsCommand, long>
{
    internal const string ChangedMeanwhile = AgencyRoleWriter.ChangedMeanwhile;

    public Task<long> Handle(SetAgencyRolePermissionsCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.WriteAsync(db, tenant, roles, currentUser, request.RoleName, current =>
            {
                var chosen = request.Permissions.ToHashSet(StringComparer.Ordinal);
                if (chosen.SetEquals(RolePermissions.For(request.RoleName)))
                    return RoleGrants.Defaults(request.RoleName);
                return chosen.ToDictionary(
                    p => p,
                    p => current.TryGetValue(p, out var scope) ? scope : PermissionScope.Agency,
                    StringComparer.Ordinal);
            },
            request.ExpectedVersion, cancellationToken);
}
