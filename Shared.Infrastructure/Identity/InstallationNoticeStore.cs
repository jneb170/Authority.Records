using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.InstallationNotices;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The installation's notice in the accounts database (roadmap 1.6, D32), each call on an accounts context of its own
/// (<see cref="AccountsContextLease"/>). Its changes are recorded as account changes are (<see cref="AccountAuditInterceptor"/>).
/// </summary>
public sealed class InstallationNoticeStore(IServiceScopeFactory scopes) : IInstallationNoticeStore
{
    public async Task<InstallationNoticeDto?> FindAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.InstallationNotices.AsNoTracking().SingleOrDefaultAsync(cancellationToken) is { } notice
            ? await ShownAsync(lease.Context, notice, cancellationToken)
            : null;
    }

    public async Task<InstallationNoticeDto> SetAsync(
        string message, DateTime atUtc, Guid setByUserId, DateTime nowUtc, Guid? expectedVersion, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var notice = await db.InstallationNotices.SingleOrDefaultAsync(cancellationToken);
        if (notice?.ConcurrencyStamp != expectedVersion)
            throw Changed();

        if (notice is null)
        {
            notice = InstallationNotice.Create(message, atUtc, setByUserId, nowUtc);
            db.InstallationNotices.Add(notice);
        }
        else
        {
            notice.Set(message, atUtc, setByUserId, nowUtc);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && expectedVersion is null)
        {
            // Two first notices at once: the row's key lets one in, and the other had not seen it.
            await using var after = AccountsContextLease.Create(scopes);
            if (await after.Context.InstallationNotices.AsNoTracking().AnyAsync(cancellationToken))
                throw Changed(ex);
            throw;
        }

        return await ShownAsync(db, notice, cancellationToken);
    }

    public async Task ClearAsync(Guid expectedVersion, CancellationToken cancellationToken = default)
    {
        await using var lease = AccountsContextLease.Create(scopes);
        var db = lease.Context;
        var notice = await db.InstallationNotices.SingleOrDefaultAsync(cancellationToken);
        if (notice?.ConcurrencyStamp != expectedVersion)
            throw Changed();
        db.InstallationNotices.Remove(notice);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static DbUpdateConcurrencyException Changed(Exception? inner = null) =>
        new("The installation's notice was changed since it was read.", inner);

    private static async Task<InstallationNoticeDto> ShownAsync(AuthDbContext db, InstallationNotice notice, CancellationToken cancellationToken)
    {
        var id = notice.SetByUserId.ToString("D");
        var by = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new { u.FirstName, u.LastName, u.Email }).SingleOrDefaultAsync(cancellationToken);
        var name = by is null ? null : $"{by.FirstName} {by.LastName}".Trim();
        return new InstallationNoticeDto(
            notice.Message, notice.AtUtc, notice.SetAtUtc, string.IsNullOrEmpty(name) ? by?.Email : name, notice.ConcurrencyStamp);
    }
}
