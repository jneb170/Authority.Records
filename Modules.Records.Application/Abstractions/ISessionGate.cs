using Modules.Records.Application.Common.Exceptions;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The session check every MediatR request and every management-service call passes (roadmap 1.5 PR 3a, D1, D5): whether
/// the browser session the work comes from (<see cref="ICurrentUserContext.BrowserUser"/>) is open, locked for inactivity
/// or ended. Work with no user, and work the host runs as a user outside any request or circuit, is no session and passes.
/// </summary>
/// <remarks>
/// The UI host's implementation (<c>Shared.Infrastructure.Identity.SessionGate</c>) asks the server's session rows, as
/// <c>SessionStateMiddleware</c> does for every request; <see cref="NoSessionGate"/> is the default for hosts without
/// sessions (the tests). PR 7b reads <see cref="SessionGateResult.LastAuthenticatedUtc"/> through it.
/// </remarks>
public interface ISessionGate
{
    Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="ISessionGate"/> found.</summary>
public enum SessionGateStatus
{
    /// <summary>Not a browser's session: work with no user, or work the host runs as a user. Never refused here.</summary>
    NoSession,

    /// <summary>The session is open and unlocked.</summary>
    Open,

    /// <summary>The session is locked for inactivity (D5): nothing but unlocking and signing out until it is unlocked.</summary>
    Locked,

    /// <summary>
    /// The session has ended, is unknown to the server, or the browser's user has no session id (D1, D2): refused as the
    /// request's cookie is.
    /// </summary>
    Ended,
}

/// <param name="LastAuthenticatedUtc">The session's sign-in or latest re-authentication, for an open session; else null.</param>
public sealed record SessionGateResult(SessionGateStatus Status, DateTime? LastAuthenticatedUtc = null)
{
    public static readonly SessionGateResult NoSession = new(SessionGateStatus.NoSession);
}

/// <summary>For hosts and tests without browser sessions: everything is <see cref="SessionGateStatus.NoSession"/>.</summary>
public sealed class NoSessionGate : ISessionGate
{
    public Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(SessionGateResult.NoSession);
}

public static class SessionGateExtensions
{
    /// <summary>The refusal for a session that has ended, as the gate words it.</summary>
    public const string EndedMessage = "Your session has ended. Sign in again.";

    /// <summary>
    /// Throws <see cref="SessionLockedException"/> while the session is locked and <see cref="UnauthorizedAccessException"/>
    /// once it has ended; returns what the gate found otherwise.
    /// </summary>
    public static async Task<SessionGateResult> EnsureOpenAsync(this ISessionGate gate, CancellationToken cancellationToken = default)
    {
        var result = await gate.CheckAsync(cancellationToken);
        return result.Status switch
        {
            SessionGateStatus.Locked => throw new SessionLockedException(),
            SessionGateStatus.Ended => throw new UnauthorizedAccessException(EndedMessage),
            _ => result,
        };
    }
}
