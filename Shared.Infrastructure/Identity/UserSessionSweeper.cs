using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Every minute (roadmap 1.5, D1, D5, D6): ends the sessions past their absolute limit, whether or not their cookie comes
/// back, with each one's <see cref="AuthenticationActions.SessionExpired"/> row; marks the sessions idle past their limit
/// locked, with each one's <see cref="AuthenticationActions.SessionLocked"/> row (PR 3a); and removes the rows of sessions
/// that ended more than <see cref="EndedRowsKept"/> ago.
/// </summary>
/// <remarks>
/// A row it writes is the session's user's, with the origin of background work (<c>System</c>), in the agency chain the
/// session's sign-in used: an exception to 1.4 D19, because the row is about a user's session and the agency's security
/// officer must see it. Ending and locking are conditional updates, so a request that finds the same session expired or
/// idle at the same moment, or a second process, writes no second row.
/// </remarks>
public sealed class UserSessionSweeper(
    IServiceScopeFactory scopes,
    ISessionStore sessions,
    ISessionLimits limits,
    TimeProvider time,
    ILogger<UserSessionSweeper> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>How long an ended session's row is kept (a technical bound, not an agency's choice).</summary>
    public static readonly TimeSpan EndedRowsKept = TimeSpan.FromDays(30);

    /// <summary>How many candidate sessions are read at a time (one query each).</summary>
    internal int PageSize { get; init; } = 500;

    /// <summary>
    /// The most pages one pass reads. The pass pages through every candidate rather than take the oldest few, so sessions
    /// still inside a longer limit cannot hold back those past a shorter one; and one that stops at this bound resumes where
    /// it stopped the next minute, so no session is out of reach however many there are.
    /// </summary>
    internal int MaxPagesPerPass { get; init; } = 20;

    /// <summary>Where the last pass stopped, when it stopped at <see cref="MaxPagesPerPass"/>; null to start from the first.</summary>
    private string? _resumeAfter;

    /// <summary>The same, for the idle sessions the pass marks locked.</summary>
    private string? _resumeIdleAfter;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The session sweep failed; it runs again in a minute.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass. Public for the tests.</summary>
    public async Task SweepAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow().UtcDateTime;

        // No agency may set less than an hour, so only sessions signed in longer ago can have reached their limit.
        var signedInBefore = now - TimeSpan.FromHours(ConfigurationKeys.MinSessionAbsoluteLimitHours);
        var after = _resumeAfter;
        _resumeAfter = null;
        for (var page = 0; page < MaxPagesPerPass; page++)
        {
            var candidates = await sessions.OpenSignedInBeforeAsync(signedInBefore, PageSize, after, cancellationToken);
            foreach (var session in candidates)
            {
                var limit = await limits.AbsoluteLimitAsync(session.AgencyIds, cancellationToken);
                if (now < session.SignedInUtc + limit || !await sessions.EndAsync(session.Id, SessionEndReasons.Expired, CancellationToken.None))
                    continue;

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SignInAuditRecorder>().RecordAsync(
                    AuthenticationActions.SessionExpired, nameof(UserSessionSweeper), session,
                    $"Session ended by the server: it reached its limit of {limit.TotalHours:0} hours after sign-in.");
            }

            if (candidates.Count < PageSize)
                break;
            after = candidates[^1].Id;
            if (page == MaxPagesPerPass - 1)
                _resumeAfter = after;
        }

        await LockIdleAsync(now, cancellationToken);

        var removed = await sessions.DeleteEndedBeforeAsync(now - EndedRowsKept, cancellationToken);
        if (removed > 0)
            logger.LogInformation("Removed {Count} session row(s) that ended more than 30 days ago.", removed);
    }

    /// <summary>
    /// Marks locked every open session idle past its limit (D5), so a session whose cookie never comes back still has its
    /// lock row; a request finds the lock by itself first if it comes sooner. Pages through every candidate as the expiry
    /// does, and resumes where it stopped.
    /// </summary>
    private async Task LockIdleAsync(DateTime now, CancellationToken cancellationToken)
    {
        // No agency may set less than five minutes, so only sessions idle longer can have reached their limit.
        var idleSince = now - TimeSpan.FromMinutes(ConfigurationKeys.MinSessionIdleLockMinutes);
        var after = _resumeIdleAfter;
        _resumeIdleAfter = null;
        for (var page = 0; page < MaxPagesPerPass; page++)
        {
            var candidates = await sessions.UnlockedIdleSinceAsync(idleSince, PageSize, after, cancellationToken);
            foreach (var session in candidates)
            {
                // Past its absolute limit (the expiry above stopped at its page cap): it ends, with its own row, rather than locks.
                if (now >= session.SignedInUtc + await limits.AbsoluteLimitAsync(session.AgencyIds, cancellationToken))
                    continue;

                var idle = await limits.IdleLockAsync(session.AgencyIds, cancellationToken);
                if (now < session.LastActivityUtc + idle || !await sessions.LockAsync(session.Id, now - idle, CancellationToken.None))
                    continue;

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SignInAuditRecorder>().RecordAsync(
                    AuthenticationActions.SessionLocked, nameof(UserSessionSweeper), session with { LockedUtc = now },
                    $"Session locked: no activity for {idle.TotalMinutes:0} minutes.");
            }

            if (candidates.Count < PageSize)
                break;
            after = candidates[^1].Id;
            if (page == MaxPagesPerPass - 1)
                _resumeIdleAfter = after;
        }
    }
}
