using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Lookups;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// A session as the checks read it: its row, and every agency its account belongs to now (for D8's strictest value).
/// </summary>
/// <param name="LimitedBy">
/// The agencies whose settings limit the session, each with its region: every one the account belongs to. For an account of a
/// region that belongs to none (a jurisdiction administrator), the region alone (roadmap 3.11, D8); for a Super user, nothing.
/// </param>
/// <param name="ActiveAgencyId">The row's stored choice of agency (classic B0, D1); null means none was made.</param>
/// <param name="HomeAgencyId">The account's own agency now; <see cref="Guid.Empty"/> for one with none.</param>
/// <param name="UsableAgencies">
/// The agencies among <paramref name="LimitedBy"/> the session may work in: active and in the account's jurisdiction, in
/// the order <see cref="ActiveAgency.Resolve(SessionState)"/> picks from (classic B0, D4).
/// </param>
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
    IReadOnlyList<AgencyInRegion> LimitedBy,
    Guid? ActiveAgencyId,
    Guid HomeAgencyId,
    IReadOnlyList<SessionAgency> UsableAgencies)
{
    public bool Ended => EndedUtc is not null;

    /// <summary>The user's latest activity (roadmap 1.5 PR 3a, D4): the sign-in until the first.</summary>
    public DateTime LastActivityUtc { get; init; }

    /// <summary>When the server marked the session locked for inactivity (D5); null while it is not marked.</summary>
    public DateTime? LockedUtc { get; init; }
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

    /// <summary>
    /// The session as the database holds it now, with its account's agencies, never from the cache: for a decision that
    /// must not rest on a copy up to <see cref="SessionStore.CacheLifetime"/> old (a switch of agency, classic B0, D6).
    /// </summary>
    Task<SessionState?> ReadAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Writes a new session's row. Throws when it cannot: the caller issues no cookie then.</summary>
    Task CreateAsync(UserSession session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the session for <paramref name="reason"/> (<see cref="SessionEndReasons"/>), if it has not ended yet. True only
    /// for the one call that ended it, across every process, so only that call writes the session's end row (D21).
    /// </summary>
    Task<bool> EndAsync(string sessionId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every open session of <paramref name="userId"/> for <paramref name="reason"/>, all but <paramref name="exceptSessionId"/>
    /// when one is given (roadmap 1.5, D15 and D21: a password changed in one session ends the others at once). Each ends in a
    /// conditional update of its own, as <see cref="EndAsync"/>, and only the sessions this call ended are returned, so the
    /// caller writes one end row for each and never a second row for one another call ended meanwhile. Shared with PR 8's
    /// deactivation and 1.6 PR 4b.
    /// </summary>
    Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(
        string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that the open session is now authenticated by <paramref name="methods"/>, and, when a factor was just proved,
    /// <paramref name="authenticatedUtc"/>. False when the session has no open row, so the caller issues no cookie for it.
    /// </summary>
    Task<bool> AuthenticatedAsync(string sessionId, string methods, DateTime? authenticatedUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores <paramref name="agencyId"/> as the open session's agency (classic B0, D1, D6), in one conditional update of the
    /// row that is <paramref name="sessionId"/>'s, belongs to <paramref name="userId"/>, has not ended and still holds
    /// <paramref name="expected"/> (null: no choice stored), so a switch never overwrites one made meanwhile. False when there
    /// is no such row. Checks nothing else: <see cref="ActiveAgencySwitcher"/> decides whether the agency may be chosen.
    /// </summary>
    Task<bool> SetActiveAgencyAsync(
        string sessionId, string userId, Guid agencyId, Guid? expected, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the open session's choice of agency back to none (classic B0, D5), only while the row still holds
    /// <paramref name="stale"/>. True only for the one call that changed it, across every process, so only that call writes
    /// its row.
    /// </summary>
    Task<bool> ClearActiveAgencyAsync(string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the user's activity now in the open session (roadmap 1.5 PR 3a, D4), in one conditional update that also
    /// decides the lock first: only a row that is not locked and whose last activity is after <paramref name="idleSinceUtc"/>
    /// (now less the idle limit) is moved, so a reload after the limit locks rather than counts. False when nothing was
    /// recorded: the session has ended, is locked, has reached the limit, or already has this activity.
    /// </summary>
    Task<bool> RecordActivityAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the open session locked (D5), only where it is not locked yet and its last activity is at or before
    /// <paramref name="idleSinceUtc"/>. True only for the one call that marked it, across every process, so only that call
    /// writes its <c>SessionLocked</c> row (D21); false when the row says otherwise (activity recorded elsewhere meanwhile).
    /// </summary>
    Task<bool> LockAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a re-authentication in the open session of <paramref name="userId"/> (D5, D19): unlocks it, and makes now its
    /// latest authentication and activity. With <paramref name="passwordOnlySinceUtc"/>, only while its last activity is
    /// after that time, so a password alone never unlocks a session that has meanwhile been inactive long enough to need the
    /// second factor too; with <paramref name="onlyUnlocked"/>, only while the row is not marked locked, so a session locked
    /// meanwhile is unlocked as such, with its own row. The session keeps its <c>sid</c> and its sign-in time (owner
    /// decision 1). False when nothing was recorded.
    /// </summary>
    Task<bool> ReauthenticatedAsync(
        string sessionId, string userId, DateTime? passwordOnlySinceUtc, bool onlyUnlocked = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Up to <paramref name="max"/> open sessions signed in before <paramref name="signedInBeforeUtc"/> (those the limit may
    /// have reached), read in one go with their accounts' agencies, in id order, after <paramref name="afterId"/> when
    /// given, so a caller can page through all of them. Not cached.
    /// </summary>
    Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(
        DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Up to <paramref name="max"/> open, unlocked sessions whose last activity is at or before <paramref name="idleSinceUtc"/>
    /// (those an idle limit may have reached), in id order after <paramref name="afterId"/>, as
    /// <see cref="OpenSignedInBeforeAsync"/>. Not cached.
    /// </summary>
    Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(
        DateTime idleSinceUtc, int max, string? afterId = null, CancellationToken cancellationToken = default);

    /// <summary>Removes the rows of sessions that ended before <paramref name="endedBeforeUtc"/>.</summary>
    Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISessionStore"/>
/// <remarks>
/// A singleton. Each call works on an accounts context of its own (<see cref="AccountsContextLease"/>), so a Blazor circuit,
/// a request and a background service never share one. Ending, locking, recording activity and re-authenticating are single
/// conditional updates, so two processes, or two requests with the same cookie, cannot both end or lock one session, and a
/// copy read from the cache never decides a lock alone (roadmap 1.5 PR 3a).
/// <para>
/// A session that ends, or works in another agency, takes with it the answers of the state system held for it (<paramref name="lookups"/>, roadmap 1G.1, D12): here, where every
/// ending and every switch passes, and not at each of the places that ask for one.
/// </para>
/// </remarks>
public sealed class SessionStore(IServiceScopeFactory scopes, TimeProvider time, LookupHold? lookups = null) : ISessionStore
{
    /// <summary>How stale another process's view of a session may be (D1).</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);

    private const int MaxCachedSessions = 20_000;

    private readonly ConcurrentDictionary<string, (SessionState? State, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Counts the changes made through this store. A read that began before a change does not cache what it read, so a
    /// session ended while another request was loading it is not served open again from the cache.
    /// </summary>
    private long _changes;

    /// <summary>Tests only: runs between a read's load and its write to the cache, where a change can overtake it.</summary>
    internal Func<string, Task>? AfterLoad { get; init; }

    public async Task<SessionState?> FindAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return null;

        var now = time.GetUtcNow();
        if (_cache.TryGetValue(sessionId, out var cached) && cached.Until > now)
            return cached.State;

        var changes = Interlocked.Read(ref _changes);
        var state = await LoadAsync(sessionId, cancellationToken);
        if (AfterLoad is { } afterLoad)
            await afterLoad(sessionId);
        if (_cache.Count >= MaxCachedSessions)
        {
            foreach (var stale in _cache.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList())
                _cache.TryRemove(stale, out _);
            if (_cache.Count >= MaxCachedSessions)
                _cache.Clear();
        }
        _cache[sessionId] = (state, now + CacheLifetime);
        // Checked after the write, not before: a change made while this read ran, or before its result went into the cache,
        // takes that result out again, so an ended session is never served open from the cache.
        if (Interlocked.Read(ref _changes) != changes)
            _cache.TryRemove(sessionId, out _);
        return state;
    }

    public Task<SessionState?> ReadAsync(string sessionId, CancellationToken cancellationToken = default) =>
        IsSessionId(sessionId) ? LoadAsync(sessionId, cancellationToken) : Task.FromResult<SessionState?>(null);

    private async Task<SessionState?> LoadAsync(string sessionId, CancellationToken cancellationToken)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var row = await accounts.Context.UserSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        return row is null ? null : (await WithAgenciesAsync(accounts.Context, [row], cancellationToken)).Single();
    }

    /// <summary>
    /// The sessions with their accounts' agencies now: each account's own and its memberships, and which of them it may work
    /// in (<see cref="AccountAgencies"/>). A change to them rotates the security stamp, which ends the session, so this
    /// cannot drift far from the agencies a session began with.
    /// </summary>
    private static async Task<List<SessionState>> WithAgenciesAsync(
        AuthDbContext db, IReadOnlyCollection<UserSession> rows, CancellationToken cancellationToken)
    {
        var accounts = await AccountAgencies.LoadAsync(db, rows.Select(r => r.UserId).ToList(), cancellationToken);

        return rows.Select(row =>
            {
                var account = accounts.GetValueOrDefault(row.UserId) ?? AccountAgencies.None;
                return new SessionState(row.Id, row.UserId, row.AgencyId, row.JurisdictionId, row.AuthenticationMethods,
                    row.SignedInUtc, row.LastAuthenticatedUtc, row.EndedUtc, row.EndReason,
                    LimitedBy(row, account),
                    row.ActiveAgencyId, account.Home, account.Usable)
                {
                    LastActivityUtc = row.LastActivityUtc,
                    LockedUtc = row.LockedUtc,
                };
            })
            .ToList();
    }

    private static IReadOnlyList<AgencyInRegion> LimitedBy(UserSession row, AccountAgencies account)
    {
        var region = account.Jurisdiction != Guid.Empty ? account.Jurisdiction : row.JurisdictionId ?? Guid.Empty;
        var agencies = account.All.Append(new AgencyInRegion(region, row.AgencyId ?? Guid.Empty))
            .Where(a => a.AgencyId != Guid.Empty)
            .DistinctBy(a => a.AgencyId)
            .ToList();
        return agencies.Count > 0 || region == Guid.Empty ? agencies : [new AgencyInRegion(region, Guid.Empty)];
    }

    public async Task CreateAsync(UserSession session, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(session.Id))
            throw new ArgumentException("A session id is 32 hexadecimal digits.", nameof(session));

        await using var accounts = AccountsContextLease.Create(scopes);
        accounts.Context.UserSessions.Add(session);
        await accounts.Context.SaveChangesAsync(cancellationToken);
        Changed(session.Id);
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
        Changed(sessionId);
        lookups?.DropSession(sessionId);
        return ended == 1;
    }

    public async Task<IReadOnlyList<SessionState>> EndUserSessionsAsync(
        string userId, string reason, string? exceptSessionId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
            return [];

        List<SessionState> open;
        await using (var accounts = AccountsContextLease.Create(scopes))
        {
            var query = accounts.Context.UserSessions.AsNoTracking().Where(s => s.UserId == userId && s.EndedUtc == null);
            if (exceptSessionId is not null)
                query = query.Where(s => s.Id != exceptSessionId);
            var rows = await query.OrderBy(s => s.Id).ToListAsync(cancellationToken);
            open = rows.Count == 0 ? [] : await WithAgenciesAsync(accounts.Context, rows, cancellationToken);
        }

        var ended = new List<SessionState>();
        foreach (var session in open)
        {
            if (await EndAsync(session.Id, reason, cancellationToken))
                ended.Add(session);
        }
        return ended;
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
        Changed(sessionId);
        return updated == 1;
    }

    public async Task<bool> SetActiveAgencyAsync(
        string sessionId, string userId, Guid agencyId, Guid? expected, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId) || agencyId == Guid.Empty)
            return false;

        await using var accounts = AccountsContextLease.Create(scopes);
        var open = accounts.Context.UserSessions.Where(s => s.Id == sessionId && s.UserId == userId && s.EndedUtc == null);
        open = expected is { } held ? open.Where(s => s.ActiveAgencyId == held) : open.Where(s => s.ActiveAgencyId == null);
        var updated = await open.ExecuteUpdateAsync(s => s.SetProperty(x => x.ActiveAgencyId, agencyId), cancellationToken);
        Changed(sessionId);
        if (updated == 1)
            lookups?.DropSession(sessionId, exceptIn: agencyId);
        return updated == 1;
    }

    public async Task<bool> ClearActiveAgencyAsync(
        string sessionId, string userId, Guid stale, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        await using var accounts = AccountsContextLease.Create(scopes);
        var cleared = await accounts.Context.UserSessions
            .Where(s => s.Id == sessionId && s.UserId == userId && s.EndedUtc == null && s.ActiveAgencyId == stale)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ActiveAgencyId, (Guid?)null), cancellationToken);
        Changed(sessionId);
        if (cleared == 1)
            lookups?.DropSession(sessionId);
        return cleared == 1;
    }

    public async Task<bool> RecordActivityAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        var now = time.GetUtcNow().UtcDateTime;
        await using var accounts = AccountsContextLease.Create(scopes);
        // Never moved back: two processes whose clocks differ a little cannot make the session older than it is.
        var recorded = await accounts.Context.UserSessions
            .Where(s => s.Id == sessionId && s.EndedUtc == null && s.LockedUtc == null
                && s.LastActivityUtc > idleSinceUtc && s.LastActivityUtc < now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityUtc, now), cancellationToken);
        if (recorded == 1)
            Changed(sessionId);
        return recorded == 1;
    }

    public async Task<bool> LockAsync(string sessionId, DateTime idleSinceUtc, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        var now = time.GetUtcNow().UtcDateTime;
        await using var accounts = AccountsContextLease.Create(scopes);
        var locked = await accounts.Context.UserSessions
            .Where(s => s.Id == sessionId && s.EndedUtc == null && s.LockedUtc == null && s.LastActivityUtc <= idleSinceUtc)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LockedUtc, (DateTime?)now), cancellationToken);
        Changed(sessionId);
        return locked == 1;
    }

    public async Task<bool> ReauthenticatedAsync(
        string sessionId, string userId, DateTime? passwordOnlySinceUtc, bool onlyUnlocked = false, CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
            return false;

        var now = time.GetUtcNow().UtcDateTime;
        await using var accounts = AccountsContextLease.Create(scopes);
        var open = accounts.Context.UserSessions.Where(s => s.Id == sessionId && s.UserId == userId && s.EndedUtc == null);
        if (passwordOnlySinceUtc is { } since)
            open = open.Where(s => s.LastActivityUtc > since);
        if (onlyUnlocked)
            open = open.Where(s => s.LockedUtc == null);
        var updated = await open.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.LockedUtc, (DateTime?)null)
            .SetProperty(x => x.LastActivityUtc, now)
            .SetProperty(x => x.LastAuthenticatedUtc, now), cancellationToken);
        Changed(sessionId);
        return updated == 1;
    }

    public async Task<IReadOnlyList<SessionState>> UnlockedIdleSinceAsync(
        DateTime idleSinceUtc, int max, string? afterId = null, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var idle = accounts.Context.UserSessions.AsNoTracking()
            .Where(s => s.EndedUtc == null && s.LockedUtc == null && s.LastActivityUtc <= idleSinceUtc);
        if (afterId is not null)
            idle = idle.Where(s => string.Compare(s.Id, afterId) > 0);
        var rows = await idle.OrderBy(s => s.Id).Take(max).ToListAsync(cancellationToken);
        return await WithAgenciesAsync(accounts.Context, rows, cancellationToken);
    }

    public async Task<IReadOnlyList<SessionState>> OpenSignedInBeforeAsync(
        DateTime signedInBeforeUtc, int max, string? afterId = null, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        var open = accounts.Context.UserSessions.AsNoTracking()
            .Where(s => s.EndedUtc == null && s.SignedInUtc < signedInBeforeUtc);
        if (afterId is not null)
            open = open.Where(s => string.Compare(s.Id, afterId) > 0);
        var rows = await open.OrderBy(s => s.Id).Take(max).ToListAsync(cancellationToken);
        return await WithAgenciesAsync(accounts.Context, rows, cancellationToken);
    }

    public async Task<int> DeleteEndedBeforeAsync(DateTime endedBeforeUtc, CancellationToken cancellationToken = default)
    {
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Context.UserSessions
            .Where(s => s.EndedUtc != null && s.EndedUtc < endedBeforeUtc)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>After a write: reads already under way cache nothing, and this process's copy of the session goes.</summary>
    private void Changed(string sessionId)
    {
        Interlocked.Increment(ref _changes);
        _cache.TryRemove(sessionId, out _);
    }

    /// <summary>A <c>sid</c> as <see cref="SignInAuditRecorder.NewSessionId"/> makes them: 32 lower-case hexadecimal digits.</summary>
    public static bool IsSessionId(string? value) =>
        value is { Length: UserSession.IdLength } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
