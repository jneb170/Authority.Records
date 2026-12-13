using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The agency's users over Identity (roadmap 1.3), each call on an accounts context of its own (see <see cref="AccountsContextLease"/>).
/// The per-visitor demo accounts and the shared demo sign-in account (<see cref="DemoUserMatching.LoginEmailConfigKey"/>)
/// are left out of the listing, as they are from the case assignees.
/// </summary>
public sealed class UserDirectory(IServiceScopeFactory scopes, IConfiguration configuration) : IUserDirectory
{
    private readonly string _demoEmail =
        DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    public async Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty)
            return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var memberIds = authDb.UserAgencies.Where(m => m.AgencyId == agencyId).Select(m => m.UserId);
        var visitorIds = authDb.UserClaims
            .Where(c => c.ClaimType == DemoUserMatching.DemoVisitorClaimType)
            .Select(c => c.UserId);

        var users = await authDb.Users.AsNoTracking()
            .Where(u => (u.AgencyId == agencyId || memberIds.Contains(u.Id)) && !visitorIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.UserName, u.IsActive, u.AgencyId, u.JurisdictionId })
            .ToListAsync(cancellationToken);
        users = users
            .Where(u => !DemoUserMatching.IsDemoEmail(u.Email, _demoEmail) && !DemoUserMatching.IsDemoEmail(u.UserName, _demoEmail))
            .ToList();

        var ids = users.Select(u => u.Id).ToList();
        var roles = await (
                from userRole in authDb.UserRoles
                join role in authDb.Roles on userRole.RoleId equals role.Id
                where ids.Contains(userRole.UserId)
                select new { userRole.UserId, Role = role.Name! })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var rolesByUser = roles.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.Role).ToHashSet(StringComparer.Ordinal));

        return users
            .Select(u =>
            {
                var name = $"{u.FirstName} {u.LastName}".Trim();
                var held = rolesByUser.GetValueOrDefault(u.Id) ?? [];
                return new AgencyUserDto(
                    Guid.Parse(u.Id),
                    string.IsNullOrWhiteSpace(name) ? (u.Email ?? u.UserName ?? u.Id) : name,
                    u.Email,
                    u.IsActive,
                    RoleNames.All.Where(held.Contains).ToArray(),
                    HasName: !string.IsNullOrWhiteSpace(name),
                    HasHomeAgency: u.AgencyId != Guid.Empty,
                    JurisdictionId: u.JurisdictionId);
            })
            .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || agencyId == Guid.Empty)
            return false;

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var id = userId.ToString();
        return await authDb.Users.AnyAsync(u => u.Id == id && u.AgencyId == agencyId, cancellationToken)
               || await authDb.UserAgencies.AnyAsync(m => m.UserId == id && m.AgencyId == agencyId, cancellationToken);
    }
}
