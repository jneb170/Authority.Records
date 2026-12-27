using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// The ticket a cookie holds, for a test's stand-in browser: issued as the cookie handler issues it, so the scheme's own
/// <c>OnSigningIn</c> runs (the second step's cookie says there what the first step found, roadmap 1.5 D14).
/// </summary>
internal static class CookieTickets
{
    public static async Task<AuthenticationTicket> IssueAsync(
        HttpContext context, string scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
    {
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var signingIn = new CookieSigningInContext(context, new AuthenticationScheme(scheme, null, typeof(CookieAuthenticationHandler)),
            options, principal, properties, new CookieOptions());
        await options.Events.SigningIn(signingIn);
        return new AuthenticationTicket(signingIn.Principal!, signingIn.Properties, scheme);
    }
}
