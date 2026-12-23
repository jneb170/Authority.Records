using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Services;

/// <summary>
/// Where a request in the UI host came from, for the audit row (roadmap 1.4, CJIS AU-3 and AU-3(1)): <c>Api</c> for
/// <c>/api/v1</c>, <c>Interface</c> for an outside system on <c>/api/v1/systems</c>, <c>Web</c> for pages and the Blazor circuit, <c>System</c> for work with neither (startup seeding,
/// the nightly reset, background services), with the client's address and the session's <c>sid</c> claim; for an outside system, whose every call is a sign-on, its key's
/// identifier stands in the session's place.
/// </summary>
/// <remarks>
/// <para>
/// An API request and a prerendered page each have their own scope and their own <c>HttpContext</c>, read here after
/// the forwarded-headers middleware, which production enables (<c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>), so behind
/// Caddy the address is the client's, not the proxy's.
/// </para>
/// <para>
/// A Blazor circuit has no usable <c>HttpContext</c> after the SignalR handshake. <c>App.razor</c> reads the address of
/// the page request that starts the circuit and passes it to <c>Routes</c> as a root component parameter, which Blazor
/// protects from the browser; <c>Routes</c> puts it in the circuit's <see cref="CircuitClientAddress"/>. The session
/// comes from the circuit's authentication state.
/// </para>
/// </remarks>
public sealed class UiAuditOrigin(
    IHttpContextAccessor accessor,
    CircuitClientAddress circuitAddress,
    AuthenticationStateProvider? authentication = null) : IAuditOrigin
{
    /// <summary>The claim naming the signed-in session (issued at sign-in, roadmap 1.4 D16).</summary>
    public const string SessionIdClaim = AuditClaims.SessionId;

    private (string Source, string? Address, string? Session)? _captured;

    public string Source => Capture().Source;
    public string? ClientAddress => Capture().Address;
    public string? SessionId => Capture().Session;

    /// <summary>Not kept either: until the key is accepted, the call is for no connection.</summary>
    public Guid? InterfaceConnectionId =>
        accessor.HttpContext is { } http && ApiRoutes.IsSystemsRequest(http) ? http.Features.Get<InterfaceCall>()?.ConnectionId : null;

    /// <summary>The circuit this scope serves has closed (<see cref="CircuitCloseHandler"/>). Never true for an HTTP request.</summary>
    public bool CallerLeft => circuitAddress.Closed;

    /// <summary>The client address of a request, IPv4-mapped addresses written as IPv4; null without one.</summary>
    public static string? AddressOf(HttpContext? http) => Normalize(http?.Connection.RemoteIpAddress);

    private (string Source, string? Address, string? Session) Capture()
    {
        if (_captured is { } captured)
            return captured;

        var http = accessor.HttpContext;
        if (ApiRoutes.IsSystemsRequest(http))
            // Not kept: until the key is accepted, the call has none to name.
            return (AuditSources.Interface, AddressOf(http), http!.Features.Get<InterfaceCall>()?.KeyIdentifier);
        if (http is not null)
        {
            var fromRequest = (
                ApiRoutes.IsApiRequest(http) ? AuditSources.Api : AuditSources.Web,
                AddressOf(http),
                http.User.FindFirst(SessionIdClaim)?.Value);
            _captured = fromRequest;
            return fromRequest;
        }

        // Routes marks the circuit when it starts, before any page sends a request. A scope it has not marked is the
        // system's own work, even one that acts as a user (the demo seeder sets a host authentication state).
        if (!circuitAddress.IsCircuit)
            return (AuditSources.System, null, null);

        var fromCircuit = (AuditSources.Web, circuitAddress.Value, CircuitUser()?.FindFirst(SessionIdClaim)?.Value);
        _captured = fromCircuit;
        return fromCircuit;
    }

    private ClaimsPrincipal? CircuitUser()
    {
        if (authentication is null)
            return null;

        try
        {
            // ServerAuthenticationStateProvider completes synchronously from the circuit's initial principal.
            var state = authentication.GetAuthenticationStateAsync();
            return state.IsCompletedSuccessfully ? state.Result.User : null;
        }
        catch (InvalidOperationException)
        {
            // No authentication state outside a circuit or a request.
            return null;
        }
    }

    private static string? Normalize(IPAddress? address) =>
        address is null ? null
        : address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString()
        : address.ToString();
}

/// <summary>
/// The client address of the page request that started this Blazor circuit (roadmap 1.4), set once by <c>Routes</c>
/// from its protected root component parameter, for <see cref="UiAuditOrigin"/>, and whether the circuit has closed.
/// Scoped: one per circuit.
/// </summary>
public sealed class CircuitClientAddress
{
    private volatile bool _closed;

    /// <summary>True once <c>Routes</c> has started in this scope, so the scope serves a Blazor circuit.</summary>
    public bool IsCircuit { get; private set; }

    public string? Value { get; private set; }

    /// <summary>
    /// True once Blazor has closed the circuit (<see cref="CircuitCloseHandler"/>), which it does before it disposes the
    /// circuit's scope. Read by a request still running on that scope, on whatever thread it continues.
    /// </summary>
    public bool Closed => _closed;

    /// <summary>Marks the scope as a circuit and records the address the first time; it does not change while the circuit lives.</summary>
    public void Set(string? address)
    {
        IsCircuit = true;
        if (Value is null && !string.IsNullOrWhiteSpace(address))
            Value = address.Length <= 64 ? address : address[..64];
    }

    /// <summary>Marks the circuit closed.</summary>
    public void MarkClosed() => _closed = true;
}

/// <summary>
/// Closes the circuit's scope in order when Blazor closes the circuit. Blazor awaits the circuit handlers' closing hooks
/// before it disposes the circuit's scope, so this one:
/// <list type="number">
/// <item>refuses the circuit's new requests and waits for its running ones (<see cref="CircuitRequests"/>, roadmap 1.6D),
/// so that Blazor does not dispose the records contexts they are reading through;</item>
/// <item>then marks the circuit closed (roadmap 1.4, CJIS AU-5): a page request still running after the wait reads
/// <see cref="IAuditOrigin.CallerLeft"/> as true when the disposal makes it fail, and <c>AuditBehavior</c> records it as
/// cancelled rather than failed. One that fails during the wait is recorded as it failed.</item>
/// </list>
/// </summary>
public sealed class CircuitCloseHandler(
    CircuitClientAddress circuit,
    CircuitRequests requests,
    ILogger<CircuitCloseHandler> logger) : CircuitHandler
{
    public override async Task OnCircuitClosedAsync(Circuit closed, CancellationToken cancellationToken)
    {
        // The wait first: nothing is disposed under a request while it lasts, so one that fails then has failed, and
        // its row says so. Only a request still running after it has its caller leave under it.
        var drained = await requests.CloseAsync(CircuitRequests.DrainTimeout);
        circuit.MarkClosed();
        if (!drained)
        {
            logger.LogWarning(
                "A closed circuit still had {Count} request(s) running after {Timeout}; its scope is disposed under them.",
                requests.Running, CircuitRequests.DrainTimeout);
        }
    }
}
