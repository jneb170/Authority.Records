using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Users' display names and agencies, each call on an accounts context of its own (see <see cref="AccountsContextLease"/>),
/// never the scope's <c>UserManager</c> or <see cref="Persistence.AuthDbContext"/>. A page's prerender and its Blazor
/// circuit are each one scope, and requests in them run at once: two sections of one page that both look names up here
/// (as the classic home's recent activity and review queues did, until classic retirement A1b removed them) threw, on
/// one shared context, "A second operation was started on this context instance".
/// </summary>
public sealed class UserLookupService(IServiceScopeFactory scopes) : IUserLookupService
{
    public async Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userId, cancellationToken);
        if (user is null) return null;
        var fullName = user.FullName;
        return string.IsNullOrWhiteSpace(fullName) ? (user.Email ?? user.UserName) : fullName;
    }

    public async Task<Guid?> GetAgencyIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userId, cancellationToken);
        return user is null || user.AgencyId == Guid.Empty ? null : user.AgencyId;
    }

    public async Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(
        IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default) =>
        (await GetNamesAsHeldAsync(userIds, jurisdictionId, cancellationToken))
            .Where(u => AccountNames.NameButNoEmail(u.Value) is not null)
            .ToDictionary(u => u.Key, u => u.Value);

    public async Task<Dictionary<Guid, string>> GetNamesAsHeldAsync(
        IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().Select(id => id.ToString()).ToList();
        if (ids.Count == 0 || jurisdictionId == Guid.Empty) return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var users = await lease.Context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.JurisdictionId == jurisdictionId)
            .Select(u => new { u.Id, u.FirstName, u.LastName })
            .ToListAsync(cancellationToken);

        return users
            .Select(u => (u.Id, Name: $"{u.FirstName} {u.LastName}".Trim()))
            .Where(u => u.Name.Length > 0)
            .ToDictionary(u => Guid.Parse(u.Id), u => u.Name);
    }

    public async Task<Dictionary<Guid, string>> GetDisplayNamesAsync(
        IEnumerable<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().Select(id => id.ToString()).ToList();
        if (ids.Count == 0) return [];

        await using var lease = AccountsContextLease.Create(scopes);
        var users = await lease.Context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToListAsync(cancellationToken);

        return users.ToDictionary(
            u => Guid.Parse(u.Id),
            u =>
            {
                var fullName = u.FullName;
                return string.IsNullOrWhiteSpace(fullName) ? (u.Email ?? u.UserName ?? u.Id) : fullName;
            });
    }

    // What UserManager.FindByIdAsync did: the user whose id is the Guid's string form, or none.
    private async Task<ApplicationUser?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty) return null;
        var id = userId.ToString();
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
    }
}
