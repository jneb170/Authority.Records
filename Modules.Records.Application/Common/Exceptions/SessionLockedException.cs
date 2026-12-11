namespace Modules.Records.Application.Common.Exceptions;

/// <summary>
/// Thrown when work is asked of a session locked for inactivity (roadmap 1.5 PR 3a, D5; CJIS AC-11, IA-5 j (11)): by
/// <c>SessionGateBehavior</c> for a MediatR request and by the management services' proxies for a call. The HTTP API answers
/// it 401 <c>session-locked</c>; the audit row of the refused request is <c>Denied</c>. Not an
/// <see cref="UnauthorizedAccessException"/>, which pages and endpoints catch as a permission refusal: a locked session is
/// told to unlock, not that it lacks a permission.
/// </summary>
public sealed class SessionLockedException : Exception
{
    public const string DefaultMessage = "Your session is locked. Unlock it to continue.";

    public SessionLockedException() : base(DefaultMessage) { }
}

/// <summary>
/// Thrown when work is asked of a browser session that has ended, or of a browser's user with no session (roadmap 1.5,
/// D1, D2): the session gate's refusal of what <c>SessionStateMiddleware</c> would have refused had the session ended a
/// moment sooner. An <see cref="UnauthorizedAccessException"/>, so what catches a refusal still catches it; the HTTP API
/// answers it 401 <c>unauthenticated</c>, as it answers the cookie.
/// </summary>
public sealed class SessionEndedException : UnauthorizedAccessException
{
    public const string DefaultMessage = "Your session has ended. Sign in again.";

    public SessionEndedException() : base(DefaultMessage) { }
}
