using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.UI.Pages.Account;

namespace Modules.Records.UI.Api;

/// <summary>
/// Signing in to the API with the same accounts, password rules, lockout and second factor as the web app. The
/// session is the web app's Identity cookie (HttpOnly, SameSite=Lax, Secure over HTTPS), so the API and the app
/// share one sign-in and no token is ever handed to the browser's script.
/// </summary>
/// <remarks>
/// There is no path that skips the second factor: an account with an authenticator gets
/// <c>second-factor-required</c> and no session until a code is accepted; an account without one, where
/// <see cref="SignInSecurityOptions.RequireMfa"/> is on, is refused (403 <c>mfa-required</c>) without a session and
/// enrols in the web app. Demo accounts are exempt, as they are on the sign-in page.
/// <see cref="Middleware.MfaEnforcementMiddleware"/> refuses a session without a second factor everywhere else in
/// the API. Every step is rate-limited per client address (<see cref="ApiOptions.SignIn"/>) and needs the
/// antiforgery token.
/// </remarks>
public static class AuthApiEndpoints
{
    public const string SignInRateLimitPolicy = "api-sign-in";

    /// <summary>Routes a session that has not passed a second factor may use: signing in, out, and the token for both.</summary>
    public static readonly string[] SecondFactorExemptPaths =
    [
        ApiRoutes.Auth + "/sign-in",
        ApiRoutes.Auth + "/sign-out",
        ApiRoutes.Auth + "/antiforgery",
        ApiRoutes.Auth + "/options",
    ];

    public static RouteGroupBuilder MapAuthApi(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Sign-in");

        auth.MapGet("/antiforgery", GetAntiforgeryToken).AllowAnonymous().Produces<AntiforgeryTokenResponse>()
            .WithSummary("Get the antiforgery token for unsafe requests")
            .WithDescription("Sets the antiforgery cookie and returns the request token to send in the header it names. Fetch it again after signing in or out.");

        auth.MapGet("/options", GetOptions).AllowAnonymous().Produces<SignInOptionsResponse>()
            .WithSummary("How this server offers sign-in")
            .WithDescription("Anonymous. Says only whether the public demo sign-in is offered, so a sign-in screen shows its button where the server would accept it.");

        auth.MapPost("/sign-in", SignInAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimitPolicy).Produces<SignInResponse>()
            .WithSummary("Sign in with email and password");

        auth.MapPost("/sign-in/mfa", SecondFactorAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimitPolicy).Produces<SignInResponse>()
            .WithSummary("Complete sign-in with an authenticator or recovery code");

        auth.MapPost("/sign-out", SignOutAsync).AllowAnonymous().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Sign out");

        auth.MapGet("/me", GetCurrentUser).Produces<CurrentUserResponse>()
            .WithSummary("Who is signed in, their agency, roles and permissions");

        auth.MapPut("/active-agency", SwitchAgencyAsync).Produces<CurrentUserResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Choose the agency this session works in")
            .WithDescription("Moves the signed-in session, for every request it makes from then on, to one of the agencies in " +
                "agencies from GET /auth/me, and answers /me for that agency. Recorded in both agencies before it takes effect: " +
                "503 audit-unavailable when it cannot be, and nothing changes. 404 not-found, one body for every reason, for an " +
                "agency the session may not work in; 400 validation for a body that names none. 409 agency-changed when another " +
                "switch moved the session meanwhile. " +
                "Choosing the agency already active changes nothing.");

        return auth;
    }

    private static IResult GetAntiforgeryToken(HttpContext http, IAntiforgery antiforgery)
    {
        // Not cached: ApiErrorMiddleware marks every API response no-store.
        var tokens = antiforgery.GetAndStoreTokens(http);
        return TypedResults.Ok(new AntiforgeryTokenResponse(AntiforgeryHeader.Name, tokens.RequestToken!));
    }

    private static IResult GetOptions(IConfiguration configuration) =>
        TypedResults.Ok(new SignInOptionsResponse(Demo.DemoSignIn.IsOffered(configuration)));

    private static async Task<IResult> SignInAsync(
        SignInRequest request,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IOptions<SignInSecurityOptions> security,
        IConfiguration configuration,
        SignInAuditRecorder audit,
        ActiveAgencySwitcher agencies)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            await audit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "ApiSignIn",
                "Sign-in refused: no user name or no password was given.", attemptedName: request.Email);
            return SignInFailed();
        }

        // An account that has not enrolled a second factor, where one is required, gets no session at all: the
        // password is checked (and counts toward lockout) only to decide which refusal to give.
        // One account for every check below. User names are email addresses in this app, but look the account up as
        // SignInManager would (by name) as well as by email, so the second-factor check can never miss the account
        // the password is then checked against.
        var user = await userManager.FindByNameAsync(request.Email) ?? await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            // The sign-in manager records this for the sign-in page; here the endpoint decides it (roadmap 1.4).
            await audit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "ApiSignIn",
                "Sign-in refused: no account has that user name.", attemptedName: request.Email);
            return SignInFailed();
        }

        if (security.Value.RequireMfa && !user.TwoFactorEnabled
            && !DemoUserMatching.IsDemoPrincipal(await signInManager.CreateUserPrincipalAsync(user), DemoEmail(configuration)))
        {
            // A refused password is recorded by the check itself; an accepted one that still gets no session, here.
            var check = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (check.Succeeded)
            {
                await audit.RecordAsync(AuthenticationActions.SecondFactorNotEnrolled, "ApiSignIn", user,
                    "Sign-in refused: the account must set up two-step sign-in first.");
            }
            return check.Succeeded
                ? ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.MfaRequiredCode, "Two-step sign-in required",
                    $"This account must set up two-step sign-in before it can use the API. Sign in to the web app to set it up ({Middleware.MfaEnforcementMiddleware.EnrollmentPath}).")
                : SignInFailed();
        }

        // lockoutOnFailure: consecutive failures lock the account (CJIS AC-7), as on the sign-in page.
        var result = await signInManager.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);

        if (result.RequiresTwoFactor)
            return TypedResults.Ok(new SignInResponse(SignInResponse.SecondFactorRequired));

        if (result.Succeeded)
            return TypedResults.Ok(new SignInResponse(SignInResponse.SignedIn, await DescribeAsync(user, signInManager, configuration, agencies)));

        return SignInFailed();
    }

    private static async Task<IResult> SecondFactorAsync(
        SecondFactorRequest request,
        HttpContext http,
        SignInManager<ApplicationUser> signInManager,
        IConfiguration configuration,
        ILoggerFactory loggers,
        SignInAuditRecorder audit,
        ActiveAgencySwitcher agencies)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
        {
            await audit.RecordAnonymousAsync(AuthenticationActions.SecondFactorFailed, "ApiSignIn",
                "Sign-in refused: the second step came without the first, or after it had expired.");
            return ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Sign in again",
                "Send your email and password first. The second step must follow within a few minutes.");
        }

        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 32)
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorFailed, "ApiSignIn", user,
                "Sign-in refused: the code was blank or too long.");
            return CodeRejected(request.UseRecoveryCode);
        }

        var result = request.UseRecoveryCode
            ? await signInManager.TwoFactorRecoveryCodeSignInAsync(LoginMfaModel.NormalizeRecoveryCode(request.Code))
            : await signInManager.TwoFactorAuthenticatorSignInAsync(
                LoginMfaModel.NormalizeAuthenticatorCode(request.Code), isPersistent: false, rememberClient: false);

        var logger = loggers.CreateLogger(typeof(AuthApiEndpoints));
        if (result.Succeeded)
        {
            if (request.UseRecoveryCode)
                logger.LogWarning("User {UserId} signed in to the API with a recovery code.", user.Id);
            return TypedResults.Ok(new SignInResponse(SignInResponse.SignedIn, await DescribeAsync(user, signInManager, configuration, agencies)));
        }

        if (result.IsLockedOut)
        {
            logger.LogWarning("User {UserId} locked out after failed second-factor attempts through the API.", user.Id);
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return SignInFailed();
        }

        return CodeRejected(request.UseRecoveryCode);
    }

    private static async Task<IResult> SignOutAsync(SignInManager<ApplicationUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static IResult GetCurrentUser(
        HttpContext http, ClaimsPrincipal user, ICurrentUserContext currentUser, IAgencyRolePermissions roles, IAgencyModules modules) =>
        TypedResults.Ok(Describe(user, http.Features.Get<ActiveAgencyFeature>(), currentUser.IsDemoUser, roles, modules));

    /// <summary>
    /// Moves the session to another of the account's agencies (classic B0, D6 to D8) through
    /// <see cref="ActiveAgencySwitcher"/>, which holds every rule: this only answers. Exempt from <c>X-Active-Agency</c>
    /// (<see cref="ApiActiveAgencyFilter"/>), so a page loaded for another agency can still switch.
    /// </summary>
    private static async Task<IResult> SwitchAgencyAsync(
        ActiveAgencyRequest request,
        ClaimsPrincipal user,
        ActiveAgencySwitcher agencies,
        ICurrentUserContext currentUser,
        IAgencyRolePermissions roles,
        IAgencyModules modules)
    {
        // A body that names no agency is a malformed request, not a refusal to record (the Contract's 400 validation).
        if (request.AgencyId == Guid.Empty)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]> { [nameof(ActiveAgencyRequest.AgencyId)] = ["Choose an agency."] },
                detail: "One or more fields are not valid.",
                title: "Validation failed",
                extensions: new Dictionary<string, object?> { ["code"] = ApiProblems.ValidationCode, ["traceId"] = System.Diagnostics.Activity.Current?.Id });
        }

        // Not the request's token: once the rows are being written, a client that goes away does not stop the move halfway.
        var result = await agencies.SwitchAsync(user, request.AgencyId, CancellationToken.None);
        return result.Outcome switch
        {
            ActiveAgencySwitchOutcome.Switched or ActiveAgencySwitchOutcome.AlreadyActive =>
                TypedResults.Ok(Describe(user, result.Active, currentUser.IsDemoUser, roles, modules)),
            ActiveAgencySwitchOutcome.SessionEnded => ApiProblems.ForStatus(StatusCodes.Status401Unauthorized),
            ActiveAgencySwitchOutcome.ChangedMeanwhile => ApiProblems.Problem(StatusCodes.Status409Conflict,
                ApiProblems.AgencyChangedCode, "Agency changed",
                "The session moved to another agency while this switch was being made, so it did not take effect. Reload to see where the session is."),
            // One body for every reason (D7): not a member, inactive, another jurisdiction's, no agency, Super.
            _ => ApiProblems.NotFound("agency", "account"),
        };
    }

    /// <summary>The principal the new session cookie carries, described as <c>/me</c> will describe it.</summary>
    private static async Task<CurrentUserResponse> DescribeAsync(
        ApplicationUser user, SignInManager<ApplicationUser> signInManager, IConfiguration configuration, ActiveAgencySwitcher agencies)
    {
        var principal = await signInManager.CreateUserPrincipalAsync(user);
        var services = signInManager.Context.RequestServices;
        // A new session works in the home agency, or where the resolver sends it when it cannot (D3, D4).
        var active = await agencies.NewSessionAsync(user, principal, signInManager.Context.RequestAborted);
        return Describe(principal, active, DemoUserMatching.IsDemoPrincipal(principal, DemoEmail(configuration)),
            services.GetRequiredService<IAgencyRolePermissions>(), services.GetRequiredService<IAgencyModules>());
    }

    /// <summary>
    /// The one description of a signed-in user, for <c>/me</c>, a sign-in and a switch: everything in the agency the session
    /// works in (<paramref name="active"/>, classic B0, D10, D11), as <see cref="HttpCurrentUserContext"/> decides each
    /// request's permissions; a jurisdiction-level permission by the user's own roles and home agency.
    /// </summary>
    private static CurrentUserResponse Describe(
        ClaimsPrincipal user, ActiveAgencyFeature? active, bool isDemo, IAgencyRolePermissions roles, IAgencyModules modules)
    {
        // None (Guid.Empty, an account none of whose agencies it may work in now) is reported as null, as for Super.
        var agencyId = active is { AgencyId: var working } && working != Guid.Empty ? working : (Guid?)null;
        var home = GuidClaim(user, "agency") is { } own && own != Guid.Empty ? own : (Guid?)null;
        var userId = GuidClaim(user, ClaimTypes.NameIdentifier) ?? Guid.Empty;
        return new(
            UserId: userId,
            Email: user.FindFirst(ClaimTypes.Email)?.Value ?? user.FindFirst(ClaimTypes.Name)?.Value,
            DisplayName: user.FindFirst(RecordsUserClaimsPrincipalFactory.FullNameClaimType)?.Value,
            AgencyId: agencyId,
            JurisdictionId: GuidClaim(user, "jurisdiction"),
            Roles: user.FindAll(ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal).ToArray(),
            Permissions: Permissions.All
                .Where(p => ActiveAgencyPermissions.IsGranted(roles, agencyId ?? Guid.Empty, home ?? Guid.Empty, userId, p, user.IsInRole))
                .ToArray(),
            IsDemoUser: isDemo,
            SwitchedOffModules: SwitchedOffModules.Of(modules, agencyId ?? Guid.Empty)
                .Select(m => new SwitchedOffModuleResponse(
                    m.Module.Key, m.Module.Name,
                    m.Cause.Key == m.Module.Key ? null : m.Cause.Key,
                    m.Cause.Key == m.Module.Key ? null : m.Cause.Name))
                .ToArray(),
            AgencyName: active?.Agencies.FirstOrDefault(a => a.Id == agencyId)?.Name,
            HomeAgencyId: home,
            Agencies: (active?.Agencies ?? [])
                .Select(a => new AgencyChoiceResponse(a.Id, a.Name, a.Code, a.Id == home))
                .ToArray());
    }

    private static Guid? GuidClaim(ClaimsPrincipal user, string type) =>
        Guid.TryParse(user.FindFirst(type)?.Value, out var id) ? id : null;

    private static string DemoEmail(IConfiguration configuration) =>
        DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    /// <summary>One answer for every failure, as on the sign-in page, so a caller cannot learn which accounts exist or are locked.</summary>
    private static IResult SignInFailed() =>
        ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Sign-in failed", LoginModel.FailedSignInMessage);

    private static IResult CodeRejected(bool recovery) =>
        ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Code not accepted",
            recovery ? "That recovery code is not valid." : "That code is not valid. Codes change every 30 seconds.");
}
