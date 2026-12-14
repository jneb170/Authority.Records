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
/// <see cref="AgencyRoleWriter"/> (D37). The page asks no confirmation of restricted access (roadmap 1.3R, R10), so this path
/// checks none and records none confirmed, until 1.3R PR 6's roles screen replaces the page and this command (R20).
/// </summary>
public sealed class SetAgencyRolePermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation) : IRequestHandler<SetAgencyRolePermissionsCommand, long>
{
    internal const string ChangedMeanwhile = AgencyRoleWriter.ChangedMeanwhile;

    public Task<long> Handle(SetAgencyRolePermissionsCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.WriteAsync(db, tenant, roles, modules, currentUser, separation, request.RoleName, state =>
                request.Permissions.Distinct(StringComparer.Ordinal).ToDictionary(
                    p => p,
                    // A permission added takes the scope the role's default holds it at (a custom role's BasedOn default,
                    // round 3 of #714's review), or agency.
                    p => state.Current.TryGetValue(p, out var scope) ? scope
                        : state.Defaults.TryGetValue(p, out var byDefault) ? byDefault : PermissionScope.Agency,
                    StringComparer.Ordinal),
            request.ExpectedVersion, confirmRestrictedAccess: null, cancellationToken);
}
