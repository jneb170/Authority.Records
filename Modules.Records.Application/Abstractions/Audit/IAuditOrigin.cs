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

    /// <summary>The signed-in session's <c>sid</c> claim. Null for background work or a session issued before it existed.</summary>
    string? SessionId { get; }
}

/// <summary>The origin of work with no request behind it: background services, startup, tests.</summary>
public sealed class SystemAuditOrigin : IAuditOrigin
{
    public static readonly SystemAuditOrigin Instance = new();

    public string Source => AuditSources.System;
    public string? ClientAddress => null;
    public string? SessionId => null;
}
