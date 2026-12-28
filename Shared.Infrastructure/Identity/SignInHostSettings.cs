using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// What a server does with sign-in settings looser than the CJIS Security Policy (roadmap 1.5 PR 7a, D18): none reaches anybody over a
/// network, and each is said, in the log at start and to administrators on every page of the React app.
/// </summary>
/// <remarks>
/// The lockout's two (AC-7) are ignored everywhere but in Development. <c>RequireMfa=false</c> (IA-2) and
/// <c>AllowInsecureCookies=true</c> are for a run on one machine, and hold for a browser on that machine only
/// (<see cref="IsThisMachine"/>; <see cref="SessionCookies.IsLoopbackHost"/> for the cookies, where a client that lies about the host
/// weakens only its own).
/// </remarks>
public static class SignInHostSettings
{
    /// <summary>The most failed tries before an account locks that AC-7 allows.</summary>
    public const int MostFailedAccessAttempts = 5;

    /// <summary>
    /// Headers a proxy adds, and what the forwarded-headers middleware leaves of them once read. A request with any of them came
    /// through a proxy, or from a client that says it did.
    /// </summary>
    private static readonly string[] ProxyHeaders =
    [
        "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded", "Via", "X-Real-IP",
        "X-Original-For", "X-Original-Host", "X-Original-Proto",
    ];

    /// <summary>
    /// Whether <paramref name="http"/>'s session needs a second factor: always where <c>RequireMfa</c> is on, and where it is off for
    /// everybody but a browser on this machine.
    /// </summary>
    public static bool RequiresSecondFactor(HttpContext http, SignInSecurityOptions options) => options.RequireMfa || !IsThisMachine(http);

    /// <summary>
    /// Whether a request came from this machine: it names a loopback host, its connection's own peer is a loopback address, and it came
    /// through no proxy. The host alone is not enough, because the client chooses it; nor is the address, because production takes it
    /// from <c>X-Forwarded-For</c>, whoever sent that. A request with no address is not from this machine. A proxy on this machine that
    /// adds none of <see cref="ProxyHeaders"/> cannot be told from a browser on it: the warning at start says so.
    /// </summary>
    public static bool IsThisMachine(HttpContext http) =>
        SessionCookies.IsLoopbackHost(http.Request.Host.Host)
        && http.Connection.RemoteIpAddress is { } peer && IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer)
        && !ProxyHeaders.Any(http.Request.Headers.ContainsKey);

    /// <summary>Whether settings looser than AC-7's lockout are ignored: everywhere but in Development, and where the environment is not known.</summary>
    public static bool HoldsLockout(IHostEnvironment? environment) => environment?.IsDevelopment() != true;

    /// <summary>The lockout Identity applies: the host's, held to AC-7's where <paramref name="hold"/>.</summary>
    internal static (int Attempts, TimeSpan Duration) Lockout(SignInSecurityOptions options, bool hold) => hold
        ? (Math.Min(options.MaxFailedAccessAttempts, MostFailedAccessAttempts), SignInSecurityOptions.AdministratorReleaseLockout)
        : (options.MaxFailedAccessAttempts, options.LockoutDuration);

    /// <summary>
    /// Each setting of this server looser than the policy, and what the server does about it, in words for its log. Empty in Development.
    /// With the demo on there is always one: anybody may look round without an account.
    /// </summary>
    /// <param name="countDemo">False leaves the demo out, for somebody it is no news to.</param>
    public static IReadOnlyList<string> LooserThanPolicy(IServiceProvider services, bool countDemo = true) => LooserThanPolicy(
        services.GetRequiredService<IOptions<SignInSecurityOptions>>().Value,
        countDemo && services.GetRequiredService<IOptions<DemoModeOptions>>().Value.Enabled,
        services.GetService<IHostEnvironment>());

    /// <inheritdoc cref="LooserThanPolicy(IServiceProvider, bool)"/>
    internal static IReadOnlyList<string> LooserThanPolicy(SignInSecurityOptions options, bool demo, IHostEnvironment? environment)
    {
        if (!HoldsLockout(environment))
            return [];

        var looser = new List<string>();
        if (!options.RequireMfa)
            looser.Add("Authentication:RequireMfa is false (CJIS IA-2). It holds only for a browser on this machine; everybody else still needs a second factor, unless a proxy on this machine passes their requests on without an X-Forwarded-For.");
        if (options.AllowInsecureCookies)
            looser.Add("Authentication:AllowInsecureCookies is true (CJIS IA-5). It holds only for requests to localhost or a loopback address.");
        if (options.MaxFailedAccessAttempts > MostFailedAccessAttempts)
            looser.Add($"Authentication:MaxFailedAccessAttempts is {options.MaxFailedAccessAttempts}, more than CJIS AC-7 allows. It is ignored: an account locks after {MostFailedAccessAttempts}.");
        if (options.LockoutMinutes > 0)
            looser.Add($"Authentication:LockoutMinutes is {options.LockoutMinutes}, and CJIS AC-7 keeps an account locked until an administrator unlocks it. It is ignored.");
        if (demo)
            looser.Add("Demo:Enabled is on: anybody may open the demo without an account of their own. Set Demo__Enabled=false on an agency's server.");
        return looser;
    }
}
