using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Infrastructure.Identity;

/// <summary>A session as the checks read it: its row, and every agency its account belongs to now (for D8's strictest value).</summary>
public sealed record SessionState(
    string Id,
    string UserId,
    Guid? AgencyId,
    Guid? JurisdictionId,
    string AuthenticationMethods,
    DateTime SignedInUtc,
    DateTime LastAuthenticatedUtc,
    DateTime? EndedUtc,
    string? EndReason,
    IReadOnlyList<Guid> AgencyIds)
{
    public bool Ended => EndedUtc is not null;
}

/// <summary>
/// The server's record of signed-in sessions (roadmap 1.5, D1): the <see cref="UserSession"/> rows in the accounts
/// database. Reads are cached for a few seconds; a change made through this store clears its own process's copy at
/// once, and another process sees it within <see cref="SessionStore.CacheLifetime"/>.
/// </summary>
public interface ISessionStore
{
    /// <summary>The session, or null when the server has no row for it.</summary>
    Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Writes a new session's row. Throws when it cannot: the caller issues no cookie then.</summary>
    Task CreateAsync(UserSession session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the session for <paramref name="reason"/> (<see cref="SessionEndReasons"/>), if it has not ended yet. True only
    /// for the one call that ended it, across every process, so only that call writes the session's end row (D21).
    /// </summary>
    Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that the open session is now authenticated by <paramref name="methods"/>, and, when a factor was just proved,
    /// <paramref name="authenticatedUtc"/>. False when the session has no open row, so the caller issues no cookie for it.
    /// </summary>
    Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default);

    /// <summary>The open sessions signed in before <paramref name="signedInBeforeUtc"/>, oldest first: those the limit may have reached.</summary>
    Task<IReadOnlyList<string>> OpenSignedInBeforeAsync(DateTime signedInBeforeUtc, int max, CancellationToken cancellationToken = default);

    /// <summary>Removes the rows of sessions that ended before <paramref name="endedBeforeUtc"/>.</summary>
    Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISessionStore"/>
/// <remarks>
/// A singleton. Each call works on an accounts context of its own (<see cref="AccountsContextLease"/>), so a Blazor circuit,
/// a request and a background service never share one. Ending and re-authenticating are single conditional updates, so two
/// processes, or two requests with the same cookie, cannot both end one session.
/// </remarks>
public sealed class SessionStore(IServiceScopeFactory scopes, TimeProvider time) : ISessionStore
{
    /// <summary>How stale another process's view of a session may be (D1).</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);

    private const int MaxCachedSessions = 20_000;

    private readonly ConcurrentDictionary<string, (SessionState? State, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

    public async Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return null;

        var now = time.GetUtcNow();
        if (_cache.TryGetValue(sessionId, out var cached) && cached.Until > now)
            return cached.State;

        var state = await LoadAsync(sessionId, cancellationToken);
        if (_cache.Count >= MaxCachedSessions)
        {
            foreach (var stale in _cache.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList())
                _cache.TryRemove(stale, out _);
            if (_cache.Count >= MaxCachedSessions)
                _cache.Clear();
        }
        _cache[sessionId] = (state, now + CacheLifetime);
        return state;
    }

    private async Task<SessionState?> LoadAsync(string sessionId, CancellationToken cancellationToken)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var db = accounts.Context;
        var row = await db.UserSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (row is null)
            return null;

        // The account's agencies now: its own and its memberships. A change to them rotates the security stamp, which ends
        // the session, so this cannot drift far from the agencies the session began with.
        var own = await db.Users.Where(u => u.Id == row.UserId).Select(u => u.AgencyId).ToListAsync(cancellationToken);
        var memberships = await db.UserAgencies.Where(m => m.UserId == row.UserId).Select(m => m.AgencyId).ToListAsync(cancellationToken);
        var agencies = own.Concat(memberships).Append(row.AgencyId ?? Guid.Empty)
            .Where(a => a != Guid.Empty).Distinct().ToList();

        return new SessionState(row.Id, row.UserId, row.AgencyId, row.JurisdictionId, row.AuthenticationMethods,
            row.SignedInUtc, row.LastAuthenticatedUtc, row.EndedUtc, row.EndReason, agencies);
    }

    public async Task CreateAsync(UserSession session, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(session.Id))
            throw new ArgumentException("A session id is 32 hexadecimal digits.", nameof(session));

        await using var accounts = AccountsContextLease.Create(scopes);
        accounts.Context.UserSessions.Add(session);
        await accounts.Context.SaveChangesAsync(cancellationToken);
        _cache.TryRemove(session.Id, out _);
    }

    public async Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        var now = time.GetUtcNow().UtcDateTime;
        await using var accounts = AccountsContextLease.Create(scopes);
        var ended = await accounts.Context.UserSessions
            .Where(s => s.Id == sessionId && s.EndedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedUtc, now).SetProperty(x => x.EndReason, reason), cancellationToken);
        _cache.TryRemove(sessionId, out _);
        return ended == 1;
    }

    public async Task<bool> AuthenticatedAsync(
        string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        await using var accounts = AccountsContextLease.Create(scopes);
        var open = accounts.Context.UserSessions.Where(s => s.Id == sessionId && s.EndedUtc == null);
        var updated = authenticatedUtc is { } at
            ? await open.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.AuthenticationMethods, methods)
                .SetProperty(x => x.LastAuthenticatedUtc, at), cancellationToken)
            : await open.ExecuteUpdateAsync(s => s.SetProperty(x => x.AuthenticationMethods, methods), cancellationToken);
        _cache.TryRemove(sessionId, out _);
        return updated == 1;
    }

    public async Task<IReadOnlyList<string>> OpenSignedInBeforeAsync(
        DateTime signedInBeforeUtc, int max, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Context.UserSessions.AsNoTracking()
            .Where(s => s.EndedUtc == null && s.SignedInUtc < signedInBeforeUtc)
            .OrderBy(s => s.SignedInUtc)
            .Select(s => s.Id)
            .Take(max)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Context.UserSessions
            .Where(s => s.EndedUtc != null && s.EndedUtc < endedBeforeUtc)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>A <c>sid</c> as <see cref="SignInAuditRecorder.NewSessionId"/> makes them: 32 lower-case hexadecimal digits.</summary>
    public static bool IsSessionId(string? value) =>
        value is { Length: UserSession.IdLength } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
