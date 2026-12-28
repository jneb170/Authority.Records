using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces.Keys;

namespace Modules.Records.UI.Api.Systems;

/// <summary>
/// The sign-in scheme of the systems routes (roadmap 1G.0, D25, D28): <c>Authorization: Bearer</c> with a connection's key, on
/// every call. A key let in gives the request its <see cref="Application.Interfaces.Systems.InterfaceCall"/>, and a principal
/// that names no user. Any other call gets one answer, <c>key-invalid</c>, whatever was wrong with it; why is in the audit
/// trail (<see cref="InterfaceKeyCallLog"/>). It is asked only on the systems routes, where the app's cookie is not read
/// (<see cref="SystemsApi"/>).
/// </summary>
public sealed class InterfaceKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    InterfaceKeyAuthenticator keys,
    InterfaceKeyCallLog calls)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "InterfaceKey";

    private const string Bearer = "Bearer ";

    /// <summary>What a header that is no bearer key counts as: present, and never a key's shape.</summary>
    private const string NoBearer = "-";

    private InterfaceKeyRefusal? _refusal;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var address = Context.Connection.RemoteIpAddress;
        var check = await keys.CheckAsync(Presented(), address,
            Request.IsHttps || IsFromThisMachine(address), Context.RequestAborted);
        if (check.Call is not { } call)
        {
            _refusal = check.Refusal;
            return AuthenticateResult.Fail("The call carried no key that works.");
        }

        // First the trail, then the call: one that cannot be recorded is not let in.
        await calls.AcceptedAsync(call, address);
        if (check.UseIsStale)
            await keys.NoteUseAsync(call, Context.RequestAborted);
        Context.Features.Set(call);
        // Authenticated, and nobody: no user id, role or agency claim for anything that reads a person's to find.
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(SchemeName)), SchemeName));
    }

    /// <summary>The refusal, recorded here so that it is counted once however often the request is authenticated.</summary>
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var retryAfter = await calls.RefusedAsync(
            _refusal ?? new InterfaceKeyRefusal(InterfaceKeyRefusalReason.NoKey), Context.Connection.RemoteIpAddress);
        if (retryAfter is { } wait)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            await ApiProblems.ForStatus(StatusCodes.Status429TooManyRequests).ExecuteAsync(Context);
            return;
        }
        Response.Headers.WWWAuthenticate = "Bearer";
        await ApiProblems.KeyInvalid().ExecuteAsync(Context);
    }

    /// <summary>
    /// A plain http:// call that crossed no network: a developer's own machine, or the demo's simulator. By the connection's own
    /// address as well as the name asked for: the name alone is the caller's word, and a call over http:// from anywhere could give
    /// <c>localhost</c>. Behind the proxy the address is the caller's, from its <c>X-Forwarded-For</c>.
    /// </summary>
    private bool IsFromThisMachine(IPAddress? address) =>
        address is not null && IPAddress.IsLoopback(address) && SessionCookies.IsLoopbackHost(Request.Host.Host);

    /// <summary>What the call gave as its key: null for no <c>Authorization</c> header, and never from anywhere else in the call.</summary>
    private string? Presented()
    {
        var header = Request.Headers[HeaderNames.Authorization];
        if (header.Count == 0)
            return null;
        // Two headers, another scheme's credentials, or a key with no scheme before it: no key, whatever it says.
        return header.Count == 1 && header[0] is { } value && value.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase)
            ? value[Bearer.Length..].Trim()
            : NoBearer;
    }
}
