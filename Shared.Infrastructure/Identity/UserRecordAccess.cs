using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Another user's <see cref="RecordAccess"/> from Identity (roadmap 1.3, PR 4c): their roles in the agency
/// (<see cref="IUserAgencyRoles"/>), asked of the agency's roles and modules as a signed-in user's are
/// (<see cref="IAgencyRolePermissions"/>), and their units today
/// (<see cref="IUserOrganization"/>). An inactive user, or one who is not of the agency, gets an access that sees nothing.
/// Each call reads on an accounts context of its own (see <see cref="AccountsContextLease"/>).
/// </summary>
public sealed class UserRecordAccess(
    IServiceScopeFactory scopes, IAgencyRolePermissions agencyRoles, IUserAgencyRoles userRoles, IUserOrganization organization) : IUserRecordAccess
{
    public async Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
    {
        var none = RecordAccess.For(agencyId, userId, static _ => false);
        if (agencyId == Guid.Empty || userId == Guid.Empty)
            return none;

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var id = userId.ToString();
        var user = await authDb.Users.AsNoTracking()
            .Where(u => u.Id == id && u.IsActive)
            .Select(u => new { u.AgencyId })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
            return none;
        var member = user.AgencyId == agencyId
                     || await authDb.UserAgencies.AnyAsync(m => m.UserId == id && m.AgencyId == agencyId, cancellationToken);
        if (!member)
            return none;

        // A jurisdiction-level power goes by the standing roles, whatever agency is asked about, as a signed-in user's does by
        // their claims (ActiveAgencyPermissions).
        var here = userRoles.RolesOf(agencyId, userId);
        var standing = userRoles.RolesOf(Guid.Empty, userId);
        Func<string, bool> IsInRole(string permission) =>
            (Permissions.IsJurisdictionLevel(permission) ? standing : here).Contains;

        return RecordAccess.For(
            agencyId,
            userId,
            permission => agencyRoles.IsGrantedToUser(agencyId, user.AgencyId, userId, permission, IsInRole(permission)),
            () => organization.For(agencyId, userId).UnitsAndAncestors,
            permission => agencyRoles.ScopeOfForUser(agencyId, user.AgencyId, userId, permission, IsInRole(permission)),
            () => organization.ScopesByUnit(agencyId)
                ? new ScopeUnits(true, [.. organization.For(agencyId, userId).UnitSubtree], [.. organization.For(agencyId, userId).DivisionSubtree])
                : new ScopeUnits(false, [], []),
            () => organization.NondisclosureByPermissionOnly(agencyId),
            () => organization.FieldContactCutoffs(agencyId));
    }
}
