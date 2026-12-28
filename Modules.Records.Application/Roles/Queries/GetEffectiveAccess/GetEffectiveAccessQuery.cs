using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.GetEffectiveAccess;

/// <summary>
/// What one user of the agency the caller works in may do there today (roadmap 1.3, PR 7a; <c>GET /api/v1/users/{id}/access</c>),
/// for the CJIS account review (AC-2, AC-6): every agency permission their roles hold in the agency, with its scope, the roles
/// it comes from, its module, and whether it reaches them today, worked out by the checks every request makes; what a role assigned
/// to them from a later day will give, dated (roadmap 1.3R PR 5b); and the
/// jurisdiction-level powers their own roles give them. A user who is not one of the agency's users as
/// <see cref="IUserDirectory"/> lists them, in the agency's jurisdiction (another agency's, another jurisdiction's member, a
/// demo visitor account, or nobody) is "User not found." alike.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetEffectiveAccessQuery(Guid UserId) : IRequest<EffectiveAccessDto>;

/// <summary>
/// A user's access in the agency. <see cref="Roles"/> are the keys of the roles they hold there today, in
/// <see cref="IAgencyRolePermissions.ActiveRoles"/> order; <see cref="HeldRoles"/> every way they hold one today or from a later day,
/// with its days. <see cref="Units"/> are their assignments today, which unit and division scope
/// and a module limited to units go by. <see cref="ScopesByUnit"/> is the agency's <c>OrganizationScope</c> (true at
/// <c>Units</c>). <see cref="Permissions"/> are in catalogue order, each one their roles hold, whether it reaches them or not.
/// <see cref="JurisdictionPowers"/> are the jurisdiction-level permissions their own roles and home agency give them (a
/// jurisdiction admin's agency set-up, the Super role's powers), which no agency's role edit changes. <see cref="DisplayName"/>
/// is "User without a name" for a user with no name set when the caller does not hold <c>admin.users</c>, which alone shows
/// emails. <see cref="Affiliation"/> says whether they are agency personnel (CJIS IA-4(4), roadmap 1.3R PR 5c), null while nobody has:
/// it identifies them, and nothing else here follows from it.
/// </summary>
public sealed record EffectiveAccessDto(
    Guid UserId,
    string DisplayName,
    bool IsActive,
    bool HasHomeAgency,
    IReadOnlyList<string> Roles,
    IReadOnlyList<HeldRoleDto> HeldRoles,
    IReadOnlyList<EffectiveUnitDto> Units,
    bool ScopesByUnit,
    IReadOnlyList<EffectivePermissionDto> Permissions,
    IReadOnlyList<string> JurisdictionPowers,
    UserAffiliation? Affiliation);

/// <summary>A unit the user is assigned to today, as primary or temporary, member or supervisor.</summary>
public sealed record EffectiveUnitDto(Guid UnitId, string Name, bool IsPrimary, bool Supervises);

/// <summary>
/// One permission the user's roles hold in the agency. <see cref="Scope"/> is the widest scope of <see cref="FromRoles"/>.
/// <see cref="InEffect"/> is what the server's check answers for the user today, by their roles, the modules and their units
/// (a deactivated account signs in to nothing, whatever it says): when it does, <see cref="EffectiveScope"/> is the scope as it
/// applies (unit and division read as agency until the agency organises access by unit, D8), and <see cref="ThroughUnits"/>
/// the listed units that cover them where its module, or a module that module needs, is limited to units (their unit, or one
/// above it; empty when none is limited); when it does not, <see cref="NotInEffect"/> says why (<see cref="NotInEffectReasons"/>)
/// and <see cref="Note"/> in words. <see cref="LaterRoles"/> are the roles assigned to them from a later day that hold it: a permission
/// only these hold is not in effect (<c>not-started</c>), with no <see cref="FromRoles"/> and the widest of their scopes.
/// </summary>
public sealed record EffectivePermissionDto(
    string Permission,
    string Area,
    string Description,
    string Module,
    string ModuleName,
    string Scope,
    IReadOnlyList<RoleSourceDto> FromRoles,
    IReadOnlyList<RoleSourceDto> LaterRoles,
    bool InEffect,
    string? EffectiveScope,
    string? NotInEffect,
    string? Note,
    IReadOnlyList<Guid> ThroughUnits);

public sealed class GetEffectiveAccessQueryValidator : AbstractValidator<GetEffectiveAccessQuery>
{
    public GetEffectiveAccessQueryValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class GetEffectiveAccessHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserDirectory users,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    IUserOrganization organization,
    IUserAffiliations affiliations,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetEffectiveAccessQuery, EffectiveAccessDto>
{
    private static readonly IReadOnlyList<string> JurisdictionLevel = Permissions.All.Where(Permissions.IsJurisdictionLevel).ToList();

    public async Task<EffectiveAccessDto> Handle(GetEffectiveAccessQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        // Looked up among the agency's users as the directory lists them, so this read reaches exactly the users the directory
        // and the holders show: not another agency's, nor a demo visitor's.
        var user = await AgencyUsers.FindAsync(users, tenant, request.UserId, cancellationToken);

        var userRoles = user.Roles.ToHashSet(StringComparer.Ordinal);
        var reading = new UserAccessReading(roles, modules, organization);
        var permissions = Permissions.Agency
            .Select(p => reading.Read(agencyId, user, p))
            .OfType<HeldPermission>()
            .Select(held =>
            {
                var info = UserAccessReading.InfoOf(held.Permission);
                var module = ModuleCatalog.ForPermission(held.Permission)
                             ?? throw new InvalidOperationException($"The permission {held.Permission} belongs to no module.");
                return new EffectivePermissionDto(
                    held.Permission,
                    info.Area,
                    info.Description,
                    module.Key,
                    module.Name,
                    PermissionScopes.NameOf(held.Scope),
                    held.FromRoles,
                    held.LaterRoles,
                    held.InEffect,
                    held.EffectiveScope is { } effective ? PermissionScopes.NameOf(effective) : null,
                    held.NotInEffect,
                    held.Note,
                    held.ThroughUnits);
            })
            .ToList();

        // A jurisdiction-level power follows the user's own roles and whether they have a home agency, never this agency's
        // roles (RolePermissions.IsGrantedInJurisdiction compares the home agency with none, so any agency stands for "one").
        var homeAgency = user.HasHomeAgency ? agencyId : Guid.Empty;
        var powers = JurisdictionLevel
            .Where(p => RolePermissions.IsGrantedInJurisdiction(p, homeAgency, userRoles.Contains))
            .ToList();

        var place = organization.For(agencyId, user.UserId);
        var unitIds = place.Units.ToList();
        var unitNames = unitIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == agencyId && unitIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        var units = place.Units
            .Select(id => new EffectiveUnitDto(id, unitNames.GetValueOrDefault(id) ?? "Unknown unit", id == place.PrimaryUnitId,
                place.SupervisedUnits.Contains(id)))
            .OrderByDescending(u => u.IsPrimary)
            .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.UnitId)
            .ToList();

        return new EffectiveAccessDto(
            user.UserId,
            OrganizationDtos.ShownName(user, currentUser.HasPermission(Permissions.AdminUsers)),
            user.IsActive,
            user.HasHomeAgency,
            user.Roles,
            UserAccessReading.RolesOf(roles, agencyId, user),
            units,
            reading.ScopesByUnit(agencyId),
            permissions,
            powers,
            await affiliations.GetAsync(agencyId, user.UserId, cancellationToken));
    }
}
