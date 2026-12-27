using Microsoft.AspNetCore.StaticAssets;
using Modules.Records.Application.Common;
using Modules.Records.UI.Api;
using Modules.Records.UI.Pages.Account;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Confines a session whose account must set a new password (<see cref="PasswordChangeReasons"/>; roadmap 1.5, D14; CJIS
/// IA-5 e, IA-5(1)(a)(2)) to <see cref="SetPasswordModel.PagePath"/>, as <see cref="MfaEnforcementMiddleware"/> confines an
/// unenrolled one to enrolment, and runs before it: for a new account the password comes first, then enrolment. Page
/// requests are redirected there; anything else (the Blazor hub, uploads, POSTs) gets 403, so no circuit opens. Under
/// <c>/api</c> every request but signing in and out, the antiforgery token and the session's own routes gets a 403 problem
/// (<c>password-change-required</c>).
/// </summary>
/// <remarks>
/// The reason comes from the cookie's claim, which the claims factory writes from the account at each sign-in and each
/// re-check of the security stamp (every minute), and which the cookie issued again after the new password no longer
/// carries. An administrator's change that sets a reason on an existing account (a password or second-factor reset) rotates
/// the stamp, which ends the account's open sessions at their next re-check, within a minute. A sign-in that finds the
/// password listed or too old (<see cref="PasswordRecheck"/>) does not: that session starts confined, and any other the
/// account has open is confined at its next re-check, until the new password ends it. Demo
/// accounts are exempt while <c>Demo:Enabled</c> (D16). Runs after authentication and <c>SessionStateMiddleware</c>, before
/// authorization.
/// </remarks>
public sealed class MustChangePasswordMiddleware(RequestDelegate next, IConfiguration configuration)
{
    /// <summary>Pages a confined session may load. Everything else is the workspace, enrolment included.</summary>
    private static readonly string[] AllowedPaths =
    [
        SetPasswordModel.PagePath,
        "/account/login",
        "/account/login-mfa",
        // A confined session locks like any other, and unlocks here (roadmap 1.5 PR 3a).
        SessionStateMiddleware.UnlockPath,
        "/account/logout",
        "/account/access-denied",
        "/error",
    ];

    private readonly string _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);
    private readonly bool _demoEnabled = configuration.GetValue("Demo:Enabled", true);

    public Task InvokeAsync(HttpContext context)
    {
        if (!MustChangePassword(context))
            return next(context);

        if (ApiRoutes.IsApiRequest(context))
        {
            return ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.PasswordChangeRequiredCode, "New password required",
                    $"This account must set a new password before it can do anything else. Set it at {SetPasswordModel.PagePath}.")
                .ExecuteAsync(context);
        }

        if (HttpMethods.IsGet(context.Request.Method) && !context.Request.Path.StartsWithSegments("/_blazor"))
        {
            var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
            context.Response.Redirect($"{context.Request.PathBase}{SetPasswordModel.PagePath}?returnUrl={Uri.EscapeDataString(returnUrl)}");
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        }

        return Task.CompletedTask;
    }

    private bool MustChangePassword(HttpContext context)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true
            || PasswordChangeReasons.Applying(user, _demoEnabled, _demoEmail) is null)
            return false;

        // Stylesheets, scripts and images are public and the page needs them (served as endpoints, after this middleware).
        if (context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null)
            return false;

        var path = context.Request.Path;
        return !AllowedPaths.Concat(AuthApiEndpoints.SecondFactorExemptPaths)
            .Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
    }
}
