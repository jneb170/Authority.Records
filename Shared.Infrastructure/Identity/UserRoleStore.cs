using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The user-role writer over Identity (roadmap 1.3 PR 7b, <see cref="IUserRoleStore"/>), each call on an accounts context
/// of its own (<see cref="AccountsContextLease"/>), as <see cref="UserDirectory"/> reads. It writes what it is told; the
/// rules are the application's (<c>UserRoleAssignment</c>, <c>LastAdministratorRule</c>).
/// </summary>
public sealed class UserRoleStore(IServiceScopeFactory scopes) : IUserRoleStore
{
    public async Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            return null;

        await using var lease = AccountsContextLease.Create(scopes);
        var id = userId.ToString("D");
        var user = await lease.Context.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.IsActive })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null)
            return null;

        var roles = await RolesOfAsync(lease.Context, [user.Id], cancellationToken);
        var memberships = await MembershipsOfAsync(lease.Context, [user.Id], cancellationToken);
        var assignments = await AssignmentsOfAsync(lease.Context, [user.Id], cancellationToken);
        return Account(userId, user.JurisdictionId, user.AgencyId, user.IsActive, roles.GetValueOrDefault(user.Id),
            memberships.GetValueOrDefault(user.Id) ?? [], assignments[user.Id]);
    }

    public async Task<IReadOnlyList<UserRoleAccount>> FindManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var ids = userIds.Select(id => id.ToString("D")).Distinct().ToList();
        var users = await lease.Context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.IsActive })
            .ToListAsync(cancellationToken);

        var roles = await RolesOfAsync(lease.Context, ids, cancellationToken);
        var memberships = await MembershipsOfAsync(lease.Context, ids, cancellationToken);
        var assignments = await AssignmentsOfAsync(lease.Context, ids, cancellationToken);
        return users
            .Select(u => Account(Guid.Parse(u.Id), u.JurisdictionId, u.AgencyId, u.IsActive, roles.GetValueOrDefault(u.Id),
                memberships.GetValueOrDefault(u.Id) ?? [], assignments[u.Id]))
            .ToList();
    }

    public async Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty)
            return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var agency = await authDb.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new { a.JurisdictionId })
            .SingleOrDefaultAsync(cancellationToken);
        if (agency is null)
            return [];

        var memberIds = authDb.UserAgencies.Where(m => m.AgencyId == agencyId).Select(m => m.UserId);
        var visitorIds = authDb.UserClaims
            .Where(c => c.ClaimType == DemoUserMatching.DemoVisitorClaimType)
            .Select(c => c.UserId);
        var users = await authDb.Users.AsNoTracking()
            .Where(u => u.JurisdictionId == agency.JurisdictionId
                        && (u.AgencyId == agencyId || memberIds.Contains(u.Id))
                        && !visitorIds.Contains(u.Id))
            .Select(u => new { u.Id, u.JurisdictionId, u.AgencyId, u.IsActive })
            .ToListAsync(cancellationToken);

        var ids = users.Select(u => u.Id).ToList();
        var roles = await RolesOfAsync(authDb, ids, cancellationToken);
        var memberships = await MembershipsOfAsync(authDb, ids, cancellationToken);
        var assignments = await AssignmentsOfAsync(authDb, ids, cancellationToken);

        return users
            .Where(u => Guid.TryParse(u.Id, out _))
            .Select(u => Account(Guid.Parse(u.Id), u.JurisdictionId, u.AgencyId, u.IsActive, roles.GetValueOrDefault(u.Id),
                memberships.GetValueOrDefault(u.Id) ?? [], assignments[u.Id]))
            .ToList();
    }

    public async Task<IReadOnlyList<RoleHolder>> GetRoleHoldersAsync(
        Guid agencyId, string role, DateOnly from, CancellationToken cancellationToken = default)
    {
        if (agencyId == Guid.Empty || string.IsNullOrEmpty(role))
            return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var agency = await authDb.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new { a.JurisdictionId })
            .SingleOrDefaultAsync(cancellationToken);
        if (agency is null)
            return [];

        // Every account of the agency, a demo visitor's included (they hold Supervisor while their visit lasts), active or not:
        // a deactivated account holds its roles again when it is activated.
        var memberIds = authDb.UserAgencies.Where(m => m.AgencyId == agencyId).Select(m => m.UserId);
        var users = await authDb.Users.AsNoTracking()
            .Where(u => u.JurisdictionId == agency.JurisdictionId && (u.AgencyId == agencyId || memberIds.Contains(u.Id)))
            .Select(u => new { u.Id, u.FirstName, u.LastName })
            .ToListAsync(cancellationToken);
        var ids = users.Select(u => u.Id).ToList();
        var roles = await RolesOfAsync(authDb, ids, cancellationToken);
        var assignments = await AssignmentsOfAsync(authDb, ids, cancellationToken);
        bool Holds(string userId) => roles.GetValueOrDefault(userId)?.Contains(role, StringComparer.Ordinal) == true
            || assignments[userId].Any(a => a.AgencyId == agencyId && a.Role == role && a.LastsUntil(from));

        return users
            .Where(u => Guid.TryParse(u.Id, out _) && Holds(u.Id))
            // The name only, never the user name, which is the email (only admin.users reads it).
            .Select(u => new RoleHolder(Guid.Parse(u.Id), $"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } name ? name : null))
            .ToList();
    }

    public async Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var authDb = lease.Context;
        var users = await authDb.Users.AsNoTracking()
            .Where(u => u.AgencyId == Guid.Empty)
            .Select(u => new
            {
                u.Id, u.JurisdictionId, u.AgencyId, u.IsActive, u.FirstName, u.LastName, u.Email,
                Jurisdiction = authDb.Jurisdictions.Where(j => j.Id == u.JurisdictionId).Select(j => j.Name).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var ids = users.Select(u => u.Id).ToList();
        var roles = await RolesOfAsync(authDb, ids, cancellationToken);
        var memberships = await MembershipsOfAsync(authDb, ids, cancellationToken);
        var assignments = await AssignmentsOfAsync(authDb, ids, cancellationToken);
        return users
            .Where(u => Guid.TryParse(u.Id, out _))
            .Select(u => new AccountWithoutHomeAgency(
                Account(Guid.Parse(u.Id), u.JurisdictionId, u.AgencyId, u.IsActive, roles.GetValueOrDefault(u.Id),
                    memberships.GetValueOrDefault(u.Id) ?? [], assignments[u.Id]),
                $"{u.FirstName} {u.LastName}".Trim(), u.Email ?? "", u.Jurisdiction))
            .ToList();
    }

    public async Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var user = await accounts.Users.FindByIdAsync(userId.ToString("D"));
        if (user is null)
            return [new UserAccountRefusal("UserNotFound", "User not found.")];

        var result = remove.Count > 0 ? await accounts.Users.RemoveFromRolesAsync(user, remove) : IdentityResult.Success;
        if (result.Succeeded && add.Count > 0)
            result = await accounts.Users.AddToRolesAsync(user, add);

        // The stamp last, whatever happened above (a removal may have been written before a failure): a session signed in
        // before or during the change ends on its next check, so none keeps roles the user no longer holds.
        var stamped = await accounts.Users.UpdateSecurityStampAsync(user);
        if (result.Succeeded)
            result = stamped;

        return result.Succeeded
            ? []
            : result.Errors.Select(e => new UserAccountRefusal(e.Code ?? "", e.Description))
                .DefaultIfEmpty(new UserAccountRefusal("", "The roles were not changed."))
                .ToList();
    }

    private static async Task<Dictionary<string, List<string>>> RolesOfAsync(
        AuthDbContext authDb, IReadOnlyCollection<string> userIds, CancellationToken cancellationToken)
    {
        var rows = await RoleNamesOf(authDb, userIds).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.Role).ToList());
    }

    /// <summary>A role a user holds, as stored: read here and by <see cref="UserAgencyRoles"/>, and nowhere else (roadmap 1.3R, R12).</summary>
    internal sealed record StandingRole(string UserId, string Role);

    internal sealed record Membership(string UserId, Guid AgencyId);

    internal static IQueryable<StandingRole> RoleNamesOf(AuthDbContext authDb, IReadOnlyCollection<string> userIds) =>
        (from userRole in authDb.UserRoles
         join role in authDb.Roles on userRole.RoleId equals role.Id
         where userIds.Contains(userRole.UserId) && role.Name != null
         select new StandingRole(userRole.UserId, role.Name!))
        .AsNoTracking();

    internal static IQueryable<Membership> MembershipsOf(AuthDbContext authDb, IReadOnlyCollection<string> userIds) =>
        authDb.UserAgencies.AsNoTracking()
            .Where(m => userIds.Contains(m.UserId))
            .Select(m => new Membership(m.UserId, m.AgencyId));

    private static async Task<Dictionary<string, List<Guid>>> MembershipsOfAsync(
        AuthDbContext authDb, IReadOnlyCollection<string> userIds, CancellationToken cancellationToken) =>
        (await MembershipsOf(authDb, userIds).ToListAsync(cancellationToken))
        .GroupBy(m => m.UserId)
        .ToDictionary(g => g.Key, g => g.Select(m => m.AgencyId).ToList());

    /// <summary>A role assigned to a user, unless it was cancelled or revoked: those grant nothing on any day (roadmap 1.3R, R11).</summary>
    internal sealed record Assigned(string UserId, AssignedRole Role);

    internal static IQueryable<Assigned> AssignmentsOf(AuthDbContext authDb, IReadOnlyCollection<string> userIds) =>
        authDb.RoleAssignments.AsNoTracking()
            .Where(a => userIds.Contains(a.UserId) && a.CancelledAtUtc == null && a.RevokedAtUtc == null)
            .Select(a => new Assigned(a.UserId, new AssignedRole(a.AgencyId, a.RoleKey, a.StartsOn, a.EndsOn)));

    private static async Task<ILookup<string, AssignedRole>> AssignmentsOfAsync(
        AuthDbContext authDb, IReadOnlyCollection<string> userIds, CancellationToken cancellationToken) =>
        (await AssignmentsOf(authDb, userIds).ToListAsync(cancellationToken))
        .ToLookup(a => a.UserId, a => a.Role, StringComparer.Ordinal);

    internal static UserRoleAccount Account(
        Guid userId, Guid jurisdictionId, Guid homeAgencyId, bool isActive, IEnumerable<string>? roles, IEnumerable<Guid> memberships,
        IEnumerable<AssignedRole> assignments)
    {
        var agencies = memberships.Where(a => a != Guid.Empty).ToHashSet();
        if (homeAgencyId != Guid.Empty)
            agencies.Add(homeAgencyId);
        var held = (roles ?? []).ToHashSet(StringComparer.Ordinal);
        // Known roles in RoleNames.All order, then any other the store holds, by name, so the order never depends on the query.
        var ordered = RoleNames.All.Where(held.Contains)
            .Concat(held.Where(r => !RoleNames.All.Contains(r, StringComparer.Ordinal)).Order(StringComparer.Ordinal))
            .ToList();
        return new UserRoleAccount(userId, jurisdictionId == Guid.Empty ? null : jurisdictionId, homeAgencyId, isActive, ordered,
            agencies.Order().ToList())
        {
            Assignments = assignments.OrderBy(a => a.StartsOn).ThenBy(a => a.Role, StringComparer.Ordinal).ToList(),
        };
    }
}
