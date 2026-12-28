using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetPermissionHolders;

/// <summary>
/// Who holds one agency permission in the agency the caller works in (roadmap 1.3, PR 7a;
/// <c>GET /api/v1/permissions/{permission}/holders</c>): the roles that hold it there, with their scopes, and a page of the
/// agency's users whose roles hold it, each with the roles it comes from and whether it reaches them today (a module switched
/// off or limited to units, or a permission it needs missing, keeps it from them; D34), and those whom a role assigned from a later
/// day will give it, dated (roadmap 1.3R PR 5b). For the role editor and the CJIS
/// account review ("who can read juvenile records?"). Users are those of <see cref="IUserDirectory"/>: the demo visitor
/// accounts and the shared demo sign-in account are left out. Every user on the page is named in the audit row.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetPermissionHoldersQuery(
    [property: AuditKeep] string Permission,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PermissionHoldersDto>;

/// <summary>
/// The holders of <see cref="Permission"/>. <see cref="ModuleEnabled"/> is false when its module, or one that module needs,
/// is switched off for the agency, which takes it from everyone; <see cref="LimitedToUnits"/> when it reaches only the users
/// assigned to some units, because its module or a module that module needs is limited to them. <see cref="ScopesByUnit"/> is the agency's <c>OrganizationScope</c> (true at
/// <c>Units</c>): until then unit and division scope reach the whole agency (D8). <see cref="Roles"/> are in
/// <see cref="IAgencyRolePermissions.ActiveRoles"/> order (the default roles, then the agency's custom roles; none retired); <see cref="Users"/> by name, then id.
/// </summary>
public sealed record PermissionHoldersDto(
    string Permission,
    string Area,
    string Description,
    string Module,
    string ModuleName,
    bool ModuleEnabled,
    bool LimitedToUnits,
    bool ScopesByUnit,
    IReadOnlyList<PermissionRoleHolderDto> Roles,
    PagedResult<PermissionUserHolderDto> Users) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Users.Items.Select(u => AuditSubject.ById(AuditSubjects.User, u.UserId));
}

/// <summary>A role that holds the permission in the agency, and the scope it holds it at.</summary>
public sealed record PermissionRoleHolderDto(string Role, string DisplayName, string Scope);

/// <summary>
/// A user whose roles hold the permission. <see cref="Scope"/> is the widest of <see cref="FromRoles"/>, their roles of today;
/// <see cref="LaterRoles"/> are those assigned to them from a later day that hold it. A user only these give it is listed with no
/// <see cref="FromRoles"/>, not in effect (<c>not-started</c>), at the widest of theirs. <see cref="InEffect"/>
/// is what the server's check answers for them today, by their roles, the modules and their units (a deactivated account,
/// <see cref="IsActive"/> false, signs in to nothing whatever it says); when it does, <see cref="EffectiveScope"/> is the scope as it applies
/// (unit and division read as agency until the agency organises access by unit), and when it does not,
/// <see cref="NotInEffect"/> says why (<see cref="NotInEffectReasons"/>). <see cref="DisplayName"/> is "User without a name"
/// for a user with no name set when the caller does not hold <c>admin.users</c>, which alone shows emails.
/// </summary>
public sealed record PermissionUserHolderDto(
    Guid UserId,
    string DisplayName,
    bool IsActive,
    bool HasHomeAgency,
    IReadOnlyList<RoleSourceDto> FromRoles,
    IReadOnlyList<RoleSourceDto> LaterRoles,
    string Scope,
    bool InEffect,
    string? EffectiveScope,
    string? NotInEffect);

public sealed class GetPermissionHoldersQueryValidator : AbstractValidator<GetPermissionHoldersQuery>
{
    private static readonly HashSet<string> Agency = new(Permissions.Agency, StringComparer.Ordinal);

    public GetPermissionHoldersQueryValidator()
    {
        RuleFor(q => q.Permission)
            .Must(p => p is not null && Agency.Contains(p))
            .WithMessage(q => $"\"{q.Permission}\" is not one of the permissions an agency's roles hold.");
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

public sealed class GetPermissionHoldersHandler(
    ITenantProvider tenant,
    IUserDirectory users,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    IUserOrganization organization,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetPermissionHoldersQuery, PermissionHoldersDto>
{
    public async Task<PermissionHoldersDto> Handle(GetPermissionHoldersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var permission = request.Permission;
        var reading = new UserAccessReading(roles, modules, organization);

        // The agency's active roles, custom ones included, by the names it gave them (1.3R PR 3a).
        var roleHolders = roles.ActiveRoles(agencyId)
            .Select(role => (Role: role, Held: roles.GrantsFor(agencyId, role).TryGetValue(permission, out var scope) ? scope : (PermissionScope?)null))
            .Where(r => r.Held is not null)
            .Select(r => new PermissionRoleHolderDto(r.Role, roles.NameOf(agencyId, r.Role), PermissionScopes.NameOf(r.Held!.Value)))
            .ToList();

        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        var holders = (await AgencyUsers.ListAsync(users, tenant, cancellationToken))
            .Select(u => (User: u, Held: reading.Read(agencyId, u, permission)))
            .Where(x => x.Held is not null)
            .Select(x => new PermissionUserHolderDto(
                x.User.UserId,
                OrganizationDtos.ShownName(x.User, managesUsers),
                x.User.IsActive,
                x.User.HasHomeAgency,
                x.Held!.FromRoles,
                x.Held.LaterRoles,
                PermissionScopes.NameOf(x.Held.Scope),
                x.Held.InEffect,
                x.Held.EffectiveScope is { } effective ? PermissionScopes.NameOf(effective) : null,
                x.Held.NotInEffect))
            .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.UserId)
            .ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(holders.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var shown = holders.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var info = UserAccessReading.InfoOf(permission);
        var module = ModuleCatalog.ForPermission(permission)
                     ?? throw new InvalidOperationException($"The permission {permission} belongs to no module.");
        return new PermissionHoldersDto(
            permission,
            info.Area,
            info.Description,
            module.Key,
            module.Name,
            modules.IsEnabled(agencyId, module.Key),
            reading.LimitsOf(agencyId, module).Count > 0,
            reading.ScopesByUnit(agencyId),
            roleHolders,
            new PagedResult<PermissionUserHolderDto>(shown, holders.Count, page, request.PageSize));
    }
}
