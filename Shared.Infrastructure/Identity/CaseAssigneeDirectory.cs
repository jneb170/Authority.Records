using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Roles;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Case assignees from Identity: active users who belong to the agency (as their primary agency
/// or through an agency membership) and hold <see cref="Permissions.CaseWork"/> there by any of its active roles (roadmap 1.3R,
/// R16), so an agency that takes case work from a role stops being offered its members.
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
            .Select(r => new CaseAssigneeDto(
                Guid.Parse(r.User.Id),
                string.IsNullOrWhiteSpace(r.User.FullName) ? (r.User.Email ?? r.User.UserName ?? r.User.Id) : r.User.FullName,
                string.Join(", ", r.Roles.Select(role => NamedRoles.InAList(agencyRoles.NameOf(agencyId, role))))))
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.UserId)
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

    /// <summary>
    /// Who may hold a case, each with the roles of theirs that hold case work, in the agency's order. Their other roles are not
    /// answered: everyone who may give a colleague a task reads this list, and it is not the place to learn who does what else.
    /// </summary>
    private async Task<List<(ApplicationUser User, IReadOnlyList<string> Roles)>> QueryAsync(
        AuthDbContext authDb, Guid agencyId, string? userId, CancellationToken cancellationToken)
    {
        var active = agencyRoles.ActiveRoles(agencyId);
        var workCases = active.Where(r => agencyRoles.For(agencyId, r).Contains(Permissions.CaseWork)).ToList();
        if (workCases.Count == 0)
            return [];

        var memberIds = authDb.UserAgencies
            .Where(m => m.AgencyId == agencyId)
            .Select(m => m.UserId);

        var query =
            from user in authDb.Users
            join userRole in authDb.UserRoles on user.Id equals userRole.UserId
            join role in authDb.Roles on userRole.RoleId equals role.Id
            where user.IsActive
                  && active.Contains(role.Name!)
                  && (user.AgencyId == agencyId || memberIds.Contains(user.Id))
            select new { user, RoleName = role.Name! };

        if (userId is not null)
            query = query.Where(x => x.user.Id == userId);

        var rows = await query.AsNoTracking().ToListAsync(cancellationToken);
        // Only people who hold case work themselves (roadmap 1.3): with the cases module limited to units, an investigator
        // outside them could not open the case they were given.
        return rows
            .GroupBy(r => r.user.Id)
            .Select(g => (User: g.First().user, Held: g.Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal)))
            .Where(p => Guid.TryParse(p.User.Id, out var id)
                        && agencyRoles.IsGranted(agencyId, id, Permissions.CaseWork, p.Held.Contains))
            .Select(p => (p.User, (IReadOnlyList<string>)workCases.Where(p.Held.Contains).ToList()))
            .ToList();
    }
}
