using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Case assignees from Identity: active users who belong to the agency (as their primary agency
/// or through an agency membership) and hold Investigator, Officer or Supervisor, of those roles that may work
/// cases (<see cref="Permissions.CaseWork"/>) in the agency, so an agency that takes case work from a role stops
/// being offered its members (roadmap 1.3).
/// <para>
/// The temporary per-visitor accounts of the public demo (marked with the demo-visitor claim)
/// can hold cases but are left out of listings, which would otherwise fill with hundreds of
/// "Demo Visitor" supervisors. The shared demo sign-in account (<see cref="DemoUserMatching.LoginEmailConfigKey"/>)
/// is left out the same way.
/// </para>
/// <para>Each call reads on an accounts context of its own (see <see cref="AccountsContextLease"/>).</para>
/// </summary>
public sealed class CaseAssigneeDirectory(
    IServiceScopeFactory scopes, IAgencyRolePermissions agencyRoles, IConfiguration configuration) : ICaseAssigneeDirectory
{
    private readonly string _demoEmail =
        DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    public async Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty)
            return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var rows = await QueryAsync(authDb, agencyId, userId: null, cancellationToken);

        var visitorIds = await authDb.UserClaims
            .Where(c => c.ClaimType == DemoUserMatching.DemoVisitorClaimType)
            .Select(c => c.UserId)
            .ToListAsync(cancellationToken);
        var hidden = visitorIds.ToHashSet(StringComparer.Ordinal);

        return rows
            .Where(r => !hidden.Contains(r.User.Id)
                        && !DemoUserMatching.IsDemoEmail(r.User.Email, _demoEmail)
                        && !DemoUserMatching.IsDemoEmail(r.User.UserName, _demoEmail))
            .GroupBy(r => r.User.Id)
            .Select(g =>
            {
                var user = g.First().User;
                var roles = g.Select(r => r.Role).ToHashSet(StringComparer.Ordinal);
                var role = RoleNames.CaseHolders.First(roles.Contains);
                var name = string.IsNullOrWhiteSpace(user.FullName) ? (user.Email ?? user.UserName ?? user.Id) : user.FullName;
                return new CaseAssigneeDto(Guid.Parse(user.Id), name, role);
            })
            .OrderBy(a => RoleOrder(a.Role))
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty)
            return null;

        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => a.Name)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || agencyId == Guid.Empty)
            return false;

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        return (await QueryAsync(authDb, agencyId, userId.ToString(), cancellationToken)).Count > 0;
    }

    private async Task<List<(ApplicationUser User, string Role)>> QueryAsync(
        AuthDbContext authDb, Guid agencyId, string? userId, CancellationToken cancellationToken)
    {
        var roleNames = RoleNames.CaseHolders
            .Where(r => agencyRoles.For(agencyId, r).Contains(Permissions.CaseWork))
            .ToList();
        if (roleNames.Count == 0)
            return [];

        var memberIds = authDb.UserAgencies
            .Where(m => m.AgencyId == agencyId)
            .Select(m => m.UserId);

        var query =
            from user in authDb.Users
            join userRole in authDb.UserRoles on user.Id equals userRole.UserId
            join role in authDb.Roles on userRole.RoleId equals role.Id
            where user.IsActive
                  && roleNames.Contains(role.Name!)
                  && (user.AgencyId == agencyId || memberIds.Contains(user.Id))
            select new { user, RoleName = role.Name! };

        if (userId is not null)
            query = query.Where(x => x.user.Id == userId);

        var rows = await query.AsNoTracking().ToListAsync(cancellationToken);
        // Only people who hold case work themselves (roadmap 1.3): with the cases module limited to units, an investigator
        // outside them could not open the case they were given.
        return rows
            .Where(r => Guid.TryParse(r.user.Id, out var id)
                        && agencyRoles.IsGranted(agencyId, id, Permissions.CaseWork, role => role == r.RoleName))
            .Select(r => (r.user, r.RoleName))
            .ToList();
    }

    private static int RoleOrder(string role) => role switch
    {
        RoleNames.Investigator => 0,
        RoleNames.Officer      => 1,
        _                      => 2,
    };
}
