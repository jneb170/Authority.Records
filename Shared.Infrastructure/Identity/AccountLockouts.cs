using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Which accounts cannot sign in now (<see cref="IAccountLockouts"/>), each call on an accounts context of its own
/// (<see cref="AccountsContextLease"/>), as <see cref="UserRoleStore"/> reads. Locked is what Identity's
/// <c>IsLockedOutAsync</c> says: a lockout that is on for the account and has not ended, by the machine's clock, as Identity reads it (the
/// host's own, which a Development test moves, decides whether a temporary password ran out).
/// </summary>
public sealed class AccountLockouts(IServiceScopeFactory scopes) : IAccountLockouts
{
    public async Task<IReadOnlyList<LockedOutAccount>> GetLockedOutAsync(Guid jurisdictionId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var now = Now(lease);
        // Few accounts carry an end at all, so whether it has passed is decided here: the tests' SQLite compares no DateTimeOffset.
        var users = await lease.Context.Users.AsNoTracking()
            .Where(u => u.JurisdictionId == jurisdictionId && u.IsActive && u.LockoutEnabled && u.LockoutEnd != null)
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName).ThenBy(u => u.Id)
            .ToListAsync(cancellationToken);
        return users
            .Where(u => IsLocked(u) && Guid.TryParse(u.Id, out _))
            .Select(u => new LockedOutAccount(Guid.Parse(u.Id), u.FullName, u.Email ?? "", TemporaryPasswords.HasExpired(u, now.UtcDateTime)))
            .ToList();
    }

    public async Task<bool> IsLockedOutAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var id = userId.ToString("D");
        var user = await lease.Context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
        return user is { IsActive: true } && IsLocked(user);
    }

    public async Task<IReadOnlySet<Guid>> GetAbleToSignInAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return new HashSet<Guid>();

        await using var lease = AccountsContextLease.Create(scopes);
        var now = Now(lease);
        var ids = userIds.Select(id => id.ToString("D")).ToList();
        var users = await lease.Context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.IsActive && u.PasswordHash != null)
            .ToListAsync(cancellationToken);
        return users
            .Where(u => !IsLocked(u) && !TemporaryPasswords.HasExpired(u, now.UtcDateTime))
            .Select(u => Guid.Parse(u.Id))
            .ToHashSet();
    }

    private static bool IsLocked(ApplicationUser user) => user.LockoutEnabled && user.LockoutEnd is { } end && end >= DateTimeOffset.UtcNow;

    private static DateTimeOffset Now(AccountsContextLease lease) => (lease.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
}
