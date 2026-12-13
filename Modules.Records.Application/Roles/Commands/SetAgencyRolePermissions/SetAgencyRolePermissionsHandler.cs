using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

/// <summary>
/// The Roles page's save (roadmap 1.3), which chooses permissions without scopes. A permission the role already holds keeps
/// the scope it holds it at (PR 5), so saving the page never widens a narrower grant made through the API, even when the
/// permissions chosen are the default ones; a permission it adds is held at the scope the role's default holds it at
/// (PR 6 narrows some), or agency-wide where the default does not hold it. The page's "Use the Default" sends
/// <c>ResetAgencyRoleCommand</c>, which puts the scopes back too. The editor's grants are checked by
/// <see cref="AgencyRoleWriter"/> (D37).
/// </summary>
public sealed class SetAgencyRolePermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation) : IRequestHandler<SetAgencyRolePermissionsCommand, long>
{
    internal const string ChangedMeanwhile = AgencyRoleWriter.ChangedMeanwhile;

    public Task<long> Handle(SetAgencyRolePermissionsCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.WriteAsync(db, tenant, roles, currentUser, separation, request.RoleName, current =>
                request.Permissions.Distinct(StringComparer.Ordinal).ToDictionary(
                    p => p,
                    p => current.TryGetValue(p, out var scope) ? scope : RoleGrants.DefaultScopeOf(request.RoleName, p),
                    StringComparer.Ordinal),
            request.ExpectedVersion, cancellationToken);
}
