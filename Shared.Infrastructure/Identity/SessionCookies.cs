using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The names and flags of the session's cookies (roadmap 1.5, D3; CJIS IA-5 o (1) n): the application, two-factor and
/// antiforgery cookies are <c>__Host-</c> cookies, so the browser itself keeps them to this host, on path <c>/</c>, and
/// sends them only over HTTPS. <c>HttpOnly</c> and <c>SameSite</c> stay as before.
/// </summary>
/// <remarks>
/// <see cref="SignInSecurityOptions.AllowInsecureCookies"/> keeps the names and flags from before 1.5 (Secure only over
/// HTTPS) for a request to <c>localhost</c> or a loopback address, and only there: the local demo and CI reach the app
/// over plain HTTP on 127.0.0.1. A request to any other host gets the secure cookies whatever the setting says. The host
/// is the one the request names; a client that names a loopback host to a networked server gets weaker cookies for its
/// own session only, and no other.
/// </remarks>
public static class SessionCookies
{
    /// <summary>The application (session) cookie.</summary>
    public const string Application = "__Host-AuthorityRecords";

    /// <summary>The cookie that carries the first step of a two-step sign-in to the second.</summary>
    public const string TwoFactorUserId = "__Host-AuthorityRecords.TwoFactor";

    /// <summary>Identity's "remember this browser" cookie (not offered by the application, named all the same).</summary>
    public const string TwoFactorRememberMe = "__Host-AuthorityRecords.TwoFactorRememberMe";

    /// <summary>Identity's external sign-in cookie (no external provider is configured, named all the same).</summary>
    public const string External = "__Host-AuthorityRecords.External";

    /// <summary>The antiforgery cookie.</summary>
    public const string Antiforgery = "__Host-AuthorityRecords.Antiforgery";

    /// <summary>
    /// True when <paramref name="context"/>'s request may have the cookies from before 1.5: the host allows insecure cookies
    /// and the request names <c>localhost</c> or a loopback address.
    /// </summary>
    public static bool AllowsInsecure(HttpContext? context, SignInSecurityOptions options) =>
        options.AllowInsecureCookies && context is not null && IsLoopbackHost(context.Request.Host.Host);

    /// <summary><c>localhost</c>, or an IPv4 or IPv6 loopback address.</summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrEmpty(host))
            return false;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>
    /// A cookie builder for <paramref name="secureName"/>, which falls back to <paramref name="insecureName"/> and the
    /// flags of <paramref name="previous"/> only where <see cref="AllowsInsecure"/> says so.
    /// </summary>
    internal static CookieBuilder For(
        CookieBuilder previous, string secureName, string insecureName,
        IHttpContextAccessor accessor, IOptionsMonitor<SignInSecurityOptions> security) =>
        new HostPrefixedCookieBuilder(secureName, insecureName, accessor, security)
        {
            HttpOnly = previous.HttpOnly,
            SameSite = previous.SameSite,
            SecurePolicy = CookieSecurePolicy.SameAsRequest,
            IsEssential = previous.IsEssential,
            Expiration = previous.Expiration,
            MaxAge = previous.MaxAge,
        };

    /// <summary>
    /// The name is chosen for the request in progress, because the cookie handlers and antiforgery read it from the options,
    /// not from the request. Path is always <c>/</c> and there is no domain, as a <c>__Host-</c> cookie must have.
    /// </summary>
    private sealed class HostPrefixedCookieBuilder(
        string secureName, string insecureName, IHttpContextAccessor accessor, IOptionsMonitor<SignInSecurityOptions> security)
        : CookieBuilder
    {
        private bool Insecure(HttpContext? context) => AllowsInsecure(context, security.CurrentValue);

        public override string? Name
        {
            get => Insecure(accessor.HttpContext) ? insecureName : secureName;
            set { }
        }

        public override string? Path
        {
            get => "/";
            set { }
        }

        public override string? Domain
        {
            get => null;
            set { }
        }

        public override CookieOptions Build(HttpContext context, DateTimeOffset expiresFrom)
        {
            var options = base.Build(context, expiresFrom);
            if (!Insecure(context))
                options.Secure = true;
            return options;
        }
    }
}
