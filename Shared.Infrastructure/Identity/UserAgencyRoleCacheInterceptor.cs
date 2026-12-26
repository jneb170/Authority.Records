using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Drops from <see cref="UserAgencyRoleCache"/> every user a save to <c>AuthDbContext</c> touches: their account, their roles or
/// their agencies (roadmap 1.3R, R15). On the context, so no writer has to remember it: the role writer, user and agency
/// administration, agency setup, the demo's visitors and seeder, and Identity itself all save through it. A bulk update or raw
/// SQL would pass it by, so none may write those tables (<c>RoleMembershipCoverageTests</c> holds it), except
/// <see cref="RecordsAuthenticatorTokenProvider"/> the step of an account's last code, which the cache does not hold.
/// </summary>
/// <remarks>
/// The users are noted before the save, while the entries still say what changes, and dropped once it is over, failed or not:
/// a failure can be reported after the database committed. Inside a transaction of the caller's they are dropped again when it
/// commits, or fails to, since until then another request still reads, and would keep, the rows as they were.
/// </remarks>
public sealed class UserAgencyRoleCacheInterceptor(UserAgencyRoleCache cache) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly ConditionalWeakTable<DbContext, Touched> _touched = new();

    private sealed class Touched
    {
        public HashSet<Guid> Users { get; } = [];
        public bool Everyone { get; set; }
    }

    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Note(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Saved(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) => Saved(eventData.Context);

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context);
        return Task.CompletedTask;
    }

    public void SaveChangesCanceled(DbContextEventData eventData) => Saved(eventData.Context);

    public Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Drop(eventData.Context, over: true);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context, over: true);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Drop(eventData.Context, over: true);

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context, over: true);
        return Task.CompletedTask;
    }

    private void Note(DbContext? context)
    {
        if (context is null)
            return;
        var touched = _touched.GetOrCreateValue(context);
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            switch (entry.Entity)
            {
                case ApplicationUser user:
                    Add(user.Id);
                    break;
                case IdentityUserRole<string> role:
                    Add(role.UserId);
                    break;
                case ApplicationUserAgency membership:
                    Add(membership.UserId);
                    break;
                case RoleAssignment assignment:
                    Add(assignment.UserId);
                    break;
                case IdentityRole:
                    touched.Everyone = true;
                    break;
            }
        }

        void Add(string userId)
        {
            if (Guid.TryParse(userId, out var id))
                touched.Users.Add(id);
        }
    }

    private void Saved(DbContext? context) => Drop(context, over: context?.Database.CurrentTransaction is null);

    private void Drop(DbContext? context, bool over)
    {
        if (context is null || !_touched.TryGetValue(context, out var touched))
            return;
        if (touched.Everyone)
            cache.InvalidateAll();
        else if (touched.Users.Count > 0)
            cache.Invalidate(touched.Users);
        if (over)
            _touched.Remove(context);
    }
}
