using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Roles.Queries.GetPermissionCatalog;

/// <summary>
/// The permissions an agency may give its roles (roadmap 1.3, PR 7a; <c>GET /api/v1/permissions</c>), in catalogue order,
/// each with what a role editor needs to know about it. The catalogue is the code's, the same in every agency; which modules
/// the agency uses is <c>GET /api/v1/modules</c>, and what each role holds <c>GET /api/v1/roles</c>.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Reference)]
public sealed record GetPermissionCatalogQuery : IRequest<IReadOnlyList<PermissionCatalogEntryDto>>;

/// <summary>
/// One agency permission. <see cref="Module"/> is the key of the module it belongs to (switching the module off takes it from
/// everyone in the agency). <see cref="Scopable"/> is true when a role may hold it at a scope narrower than agency now, and
/// <see cref="Scopes"/> lists the scopes it may be held at, narrowest first (agency alone for most). <see cref="Requires"/> are
/// the permissions it is held only together with (D34). <see cref="RestrictedAccess"/> marks a restricted-access permission
/// (<see cref="RolePermissions.RestrictedAccess"/>: it opens records or details the rest of the agency may not see, or is a
/// duty kept apart from administration), which the agency administrator does not hold by default (D27). <see cref="HeldOnlyBy"/>
/// is the key of the one role that can hold it (<see cref="RolePermissions.HeldOnlyBy"/>); null where any role can.
/// </summary>
public sealed record PermissionCatalogEntryDto(
    string Permission,
    string Area,
    string Description,
    string Module,
    string ModuleName,
    bool Scopable,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<string> Requires,
    bool RestrictedAccess,
    string? HeldOnlyBy);

public sealed class GetPermissionCatalogHandler : IRequestHandler<GetPermissionCatalogQuery, IReadOnlyList<PermissionCatalogEntryDto>>
{
    private static readonly IReadOnlyList<PermissionCatalogEntryDto> Entries = Permissions.Agency.Select(Entry).ToList();

    public Task<IReadOnlyList<PermissionCatalogEntryDto>> Handle(GetPermissionCatalogQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Entries);

    private static PermissionCatalogEntryDto Entry(string permission)
    {
        var info = UserAccessReading.InfoOf(permission);
        // Every agency permission is in exactly one module (ModuleCatalogTests).
        var module = ModuleCatalog.ForPermission(permission)
                     ?? throw new InvalidOperationException($"The permission {permission} belongs to no module.");
        var scopes = PermissionScopes.AllowedFor(permission);
        return new PermissionCatalogEntryDto(
            permission,
            info.Area,
            info.Description,
            module.Key,
            module.Name,
            scopes.Count > 1,
            scopes.Select(PermissionScopes.NameOf).ToList(),
            PermissionCatalog.Requires(permission).Order(StringComparer.Ordinal).ToList(),
            RolePermissions.RestrictedAccess.Contains(permission),
            RolePermissions.HeldOnlyBy.GetValueOrDefault(permission));
    }
}
