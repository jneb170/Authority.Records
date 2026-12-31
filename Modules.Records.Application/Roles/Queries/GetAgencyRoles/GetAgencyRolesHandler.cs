using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Queries.GetAgencyRoles;

public sealed class GetAgencyRolesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<GetAgencyRolesQuery, IReadOnlyList<AgencyRoleDto>>
{
    public async Task<IReadOnlyList<AgencyRoleDto>> Handle(GetAgencyRolesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var rows = await db.AgencyRoles
            .AsNoTracking()
            .Where(r => r.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        // A row the code does not know holds nothing and is not listed (AgencyRoleNames.Counts).
        var stored = rows.Where(AgencyRoleNames.Counts).ToDictionary(r => r.RoleName, StringComparer.Ordinal);

        // The default roles in the code's order, then the agency's custom roles by name (then key, so the order never depends
        // on the query).
        var custom = stored.Values
            .Where(r => !AgencyRoleNames.IsDefaultKey(r.RoleName))
            .OrderBy(r => AgencyRoleNames.NameShown(r.RoleName, r), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.RoleName, StringComparer.Ordinal)
            .Select(r => r.RoleName);

        // What the caller holds for good, for whether they may accept what a role's default gained (1.3R, R9).
        var callerHolds = roles.ScopesGrantedBy(agencyId, currentUser.HoldsRoleForGood);

        var custody = await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken);
        var custodianNotice = custody.RoleNotice((await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).RequiresAnotherUser);

        return RoleNames.Agency.Concat(custom)
            .Select(role => (Role: role, Row: stored.GetValueOrDefault(role)))
            .Where(r => request.IncludeRetired || r.Row?.IsRetired != true)
            .Select(r => Describe(r.Role, r.Row, PendingDefaults.Read(r.Role, r.Row, callerHolds, currentUser.HoldsRoleNowOrLater(r.Role)),
                r.Role == RoleNames.CustodianOfRecords ? custodianNotice : null, currentUser.HoldsRoleForGood(r.Role)))
            .ToList();
    }

    private static AgencyRoleDto Describe(string role, AgencyRole? row, IReadOnlyList<PendingDefault> pending, string? notice, bool heldForGood)
    {
        var isCustom = !AgencyRoleNames.IsDefaultKey(role);
        // A custom role is compared with the default it is based on (1.3R, R8); a default role with its own.
        var defaultGrants = RoleGrants.DefaultsOf(role, row);
        var defaults = InCatalogueOrder(defaultGrants.Keys.ToHashSet(StringComparer.Ordinal));
        // As the resolver does (RoleGrants.Held): a stored role always holds its locked permissions, and only agency
        // permissions at a scope they may be held at (InCatalogueOrder keeps the catalogue's order).
        var grants = RoleGrants.Held(role, row);
        var held = InCatalogueOrder(grants.Keys.ToHashSet(StringComparer.Ordinal));
        return new AgencyRoleDto(
            role,
            row?.Description ?? (isCustom ? string.Empty : PermissionCatalog.DescribeRole(role)),
            held,
            defaults,
            InCatalogueOrder(RolePermissions.LockedFor(role)),
            row is not null && (row.IsCustomized || row.IsLegacy),
            row?.Version ?? 0,
            held.Select(p => new RoleGrantDto(p, PermissionScopes.NameOf(grants[p]))).ToList(),
            AgencyRoleNames.NameShown(role, row),
            row?.IsLegacy == true ? AgencyRole.LegacyBasis : null,
            (isCustom ? AgencyRoleKind.Custom : AgencyRoleKind.Default).ToString(),
            isCustom ? row?.BasedOn : null,
            row?.IsRetired == true,
            defaults.Select(p => new RoleGrantDto(p, PermissionScopes.NameOf(defaultGrants[p]))).ToList(),
            pending.Select(p => new PendingDefaultDto(
                p.Permission, PermissionScopes.NameOf(p.Scope), p.Needs, p.CanAccept, p.CanAccept && !p.HeldByEditor, p.Refusal ?? p.Unmet)).ToList(),
            notice,
            heldForGood);
    }

    private static IReadOnlyList<string> InCatalogueOrder(IReadOnlySet<string> permissions)
        => Permissions.Agency.Where(permissions.Contains).ToArray();
}
