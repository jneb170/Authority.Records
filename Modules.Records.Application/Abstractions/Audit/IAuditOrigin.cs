namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Where the current request came from, for the audit row (CJIS AU-3 and AU-3(1): source, address, session). The host
/// implements it: from <c>HttpContext</c> for <c>/api/v1</c> and Razor Pages, from the circuit's first request for Blazor.
/// The default, for background work and tests, is <see cref="AuditSources.System"/> with no address or session.
/// </summary>
public interface IAuditOrigin
{
    /// <summary>One of <see cref="AuditSources"/>.</summary>
    string Source { get; }

    /// <summary>The client's IP address, after the forwarded-headers middleware. Null when there is none.</summary>
    string? ClientAddress { get; }

    /// <summary>The signed-in session's <c>sid</c> claim. For an outside
    /// system's call its key's identifier (roadmap 1G.0). Null for background work or a session issued before it existed.</summary>
    string? SessionId { get; }

    /// <summary>
    /// The connection an outside system's call was let in for (roadmap 1G.0, D33), for the row's payload. Null for everything
    /// else, and for a call whose key has not been accepted.
    /// </summary>
    Guid? InterfaceConnectionId => null;

    /// <summary>
    /// True once the caller has gone: a Blazor circuit that closed (its tab was closed or reloaded) while a page's request
    /// was still running. The UI host waits for such a request before Blazor disposes the circuit's scope, up to a limit
    /// (roadmap 1.6D); one still running after it has the contexts it reads through disposed under it, so what it throws
    /// next is its caller leaving, not a failure.
    /// False for an HTTP request, whose scope lives until its response (a client that aborts cancels the request's
    /// token instead), and for work with no caller.
    /// </summary>
    bool CallerLeft => false;
}

/// <summary>The origin of work with no request behind it: background services, startup, tests.</summary>
public sealed class SystemAuditOrigin : IAuditOrigin
{
    public static readonly SystemAuditOrigin Instance = new();

    public string Source => AuditSources.System;
    public string? ClientAddress => null;
    public string? SessionId => null;
}
