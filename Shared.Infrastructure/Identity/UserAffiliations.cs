using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The agency or non-agency markers (roadmap 1.3R PR 5c, <see cref="IUserAffiliations"/>), each call on an accounts context of its own
/// (<see cref="AccountsContextLease"/>). A change is recorded as account changes are (<see cref="AccountAuditInterceptor"/>), with what
/// the marker was: the column is its own concurrency token, so the row in the log is never about a value somebody else had replaced.
/// </summary>
public sealed class UserAffiliations(IServiceScopeFactory scopes) : IUserAffiliations
{
    public async Task<UserAffiliation?> GetAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var id = userId.ToString("D");
        return (await lease.Context.UserAgencyAttributes.AsNoTracking()
            .SingleOrDefaultAsync(a => a.UserId == id && a.AgencyId == agencyId, cancellationToken))?.Affiliation;
    }

    public async Task<IReadOnlyDictionary<Guid, UserAffiliation>> GetAllAsync(Guid agencyId, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var rows = await lease.Context.UserAgencyAttributes.AsNoTracking()
            .Where(a => a.AgencyId == agencyId)
            .Select(a => new { a.UserId, a.Affiliation })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(a => Guid.Parse(a.UserId), a => a.Affiliation);
    }

    public async Task SetAsync(Guid agencyId, Guid userId, UserAffiliation? affiliation, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var id = userId.ToString("D");
        var row = await db.UserAgencyAttributes.SingleOrDefaultAsync(a => a.UserId == id && a.AgencyId == agencyId, cancellationToken);
        var isNew = row is null;
        switch (row, affiliation)
        {
            case (null, { } first):
                db.UserAgencyAttributes.Add(UserAgencyAttributes.Create(id, agencyId, first));
                break;
            case ({ } kept, { } next):
                kept.SetAffiliation(next);
                break;
            case ({ } removed, null):
                db.UserAgencyAttributes.Remove(removed);
                break;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || (isNew && AppDbContext.IsUniqueViolation(ex.InnerException)))
        {
            throw new DbUpdateConcurrencyException("Someone else changed this marker at the same time. Reload it and try again.", ex);
        }
    }

    /// <summary>
    /// Takes away, on <paramref name="db"/> and for its next save, the markers of <paramref name="userId"/> in
    /// <paramref name="agencies"/>, or in every agency when null: what an agency said of somebody who left is not still so when they come
    /// back, perhaps as a contractor. The log keeps what it was.
    /// </summary>
    public static async Task RemoveAllAsync(
        AuthDbContext db, string userId, IReadOnlyCollection<Guid>? agencies, CancellationToken cancellationToken = default)
    {
        if (agencies is { Count: 0 })
            return;
        var rows = await db.UserAgencyAttributes.Where(a => a.UserId == userId).ToListAsync(cancellationToken);
        db.UserAgencyAttributes.RemoveRange(rows.Where(a => agencies is null || agencies.Contains(a.AgencyId)));
    }
}
