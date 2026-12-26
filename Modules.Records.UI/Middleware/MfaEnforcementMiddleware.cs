using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Common;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Middleware;

/// <summary>
/// Enforces <see cref="SignInSecurityOptions.RequireMfa"/> (CJIS IA-2(1) and IA-2(2)): a signed-in
/// session that did not pass a second factor can reach only the sign-in, sign-out, unlock and MFA enrollment
/// pages. Page requests are redirected to enrollment; anything else (the Blazor hub, mugshot
/// uploads, POSTs) gets 403, so an old tab cannot keep working through an existing circuit. The HTTP
/// API never redirects: every request under <c>/api</c> except signing in and out gets a 403 problem
/// (<c>mfa-required</c>), whatever its method.
/// </summary>
/// <remarks>
/// Demo accounts are exempt while the server runs the demo (<c>Demo:Enabled</c>; roadmap 1.5, D16): their sign-in is
/// public by design, and a second factor on a shared account would lock every other visitor out. <c>RequireMfa=false</c>
/// excuses only a browser on this machine (<see cref="SignInHostSettings.RequiresSecondFactor"/>, D18). Runs after
/// authentication, before authorization.
/// </remarks>
public sealed class MfaEnforcementMiddleware(RequestDelegate next, IOptions<SignInSecurityOptions> options, IConfiguration configuration)
{
    public const string EnrollmentPath = "/account/mfa";

    /// <summary>Razor Pages that work without a second factor. Everything else is the workspace.</summary>
    private static readonly string[] AllowedPaths =
    [
        EnrollmentPath,
        "/account/login",
        "/account/login-mfa",
        // Roadmap 1.5 PR 3a: a session that must still enrol locks like any other, and unlocks here.
        SessionStateMiddleware.UnlockPath,
        "/account/logout",
        "/account/access-denied",
        "/error",
    ];

    private readonly bool _demoEnabled = Demo.DemoSignIn.IsOffered(configuration);
    private readonly string _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    public Task InvokeAsync(HttpContext context)
    {
        if (!MustEnroll(context))
            return next(context);

        if (ApiRoutes.IsApiRequest(context))
        {
            return ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.MfaRequiredCode, "Two-step sign-in required",
                    $"This session has not passed a second factor. Set up two-step sign-in at {EnrollmentPath} and sign in again.")
                .ExecuteAsync(context);
        }

        if (HttpMethods.IsGet(context.Request.Method) && !context.Request.Path.StartsWithSegments("/_blazor"))
        {
            var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
            context.Response.Redirect($"{EnrollmentPath}?returnUrl={Uri.EscapeDataString(returnUrl)}");
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
        }

        return Task.CompletedTask;
    }

    private bool MustEnroll(HttpContext context)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true
            || SignInSecurityOptions.IsMultiFactorSession(user)
            || DemoUserMatching.IsExemptAsDemo(user, _demoEnabled, _demoEmail)
            || !SignInHostSettings.RequiresSecondFactor(context, options.Value))
            return false;

        // Stylesheets, scripts and images are public (anonymous visitors get them too) and the
        // enrollment page needs them. MapStaticAssets serves them as endpoints, after this middleware.
        if (context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null)
            return false;

        var path = context.Request.Path;

        // Roadmap 1.5 (D14): a session that must set a new password does that first, then enrols, so the page that sets it
        // is open to it here (MustChangePasswordMiddleware, before this one, keeps it there). An unenrolled session without
        // that need still enrols before anything else.
        if (PasswordChangeReasons.Of(user) is not null
            && path.StartsWithSegments(Pages.Account.SetPasswordModel.PagePath, StringComparison.OrdinalIgnoreCase))
            return false;

        return !AllowedPaths.Concat(AuthApiEndpoints.SecondFactorExemptPaths)
            .Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
    }
}
