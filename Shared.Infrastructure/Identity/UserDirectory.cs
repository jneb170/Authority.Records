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
public sealed class UserDirectory(IServiceScopeFactory scopes, IUserAgencyRoles userRoles, IConfiguration configuration) : IUserDirectory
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

        var ids = users.Select(u => Guid.Parse(u.Id)).ToList();
        var roles = userRoles.RolesOf(agencyId, ids);
        var holdings = userRoles.HoldingsNowOrLater(agencyId, ids);

        return users
            .Select(u =>
            {
                var name = $"{u.FirstName} {u.LastName}".Trim();
                var id = Guid.Parse(u.Id);
                return new AgencyUserDto(
                    id,
                    string.IsNullOrWhiteSpace(name) ? (u.Email ?? u.UserName ?? u.Id) : name,
                    u.Email,
                    u.IsActive,
                    roles[id],
                    HasName: !string.IsNullOrWhiteSpace(name) && AccountNames.NameButNoEmail(name) is not null,
                    HasHomeAgency: u.AgencyId != Guid.Empty,
                    JurisdictionId: u.JurisdictionId,
                    Holdings: holdings[id]);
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
