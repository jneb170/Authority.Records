using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Services;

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
/// enrols in the web app. Demo accounts are exempt while the server runs the demo, as they are on the sign-in page.
/// <see cref="Middleware.MfaEnforcementMiddleware"/> refuses a session without a second factor everywhere else in
/// the API. Both sign-in steps and re-authentication have the limits on wrong tries their pages have, in one count with them
/// (<see cref="SignInThrottle"/>, roadmap 1.5 PR 7a). All need the antiforgery token.
/// </remarks>
public static class AuthApiEndpoints
{
    private const string TooManyTries =
        "429 rate-limited, with nothing checked, after too many wrong passwords or codes from the client's address: 10 a minute for " +
        "one account and 60 in all, on this route and the web app's own page together. A right one never counts.";

    /// <summary>The session's idle lock and end (roadmap 1.5 PR 3a); <c>/activity</c> under it reports the user's input.</summary>
    public const string SessionPath = ApiRoutes.Auth + "/session";

    /// <summary>Unlocking, or re-authenticating in an open session (roadmap 1.5 PR 3a, D5, D19).</summary>
    public const string ReauthenticatePath = ApiRoutes.Auth + "/reauthenticate";

    /// <summary>
    /// Routes a session that has not passed a second factor may use: signing in, out, the token for both, and the session's
    /// lock, activity and unlock (roadmap 1.5 PR 3a: such a session locks too).
    /// </summary>
    public static readonly string[] SecondFactorExemptPaths =
    [
        ApiRoutes.Auth + "/sign-in",
        ApiRoutes.Auth + "/sign-out",
        ApiRoutes.Auth + "/antiforgery",
        ApiRoutes.Auth + "/options",
        SessionPath,
        ReauthenticatePath,
    ];

    public static RouteGroupBuilder MapAuthApi(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Sign-in");

        auth.MapGet("/antiforgery", GetAntiforgeryToken).AllowAnonymous().Produces<AntiforgeryTokenResponse>()
            .WithSummary("Get the antiforgery token for unsafe requests")
            .WithDescription("Sets the antiforgery cookie and returns the request token to send in the header it names. Fetch it again after signing in or out.");

        auth.MapGet("/options", GetOptions).AllowAnonymous().Produces<SignInOptionsResponse>()
            .WithSummary("How this server offers sign-in")
            .WithDescription("Anonymous. The notice a client shows before it asks for any credential (its text, its version and whether the " +
                "user must tick it), and whether the public demo sign-in is offered, so a sign-in screen shows its button where the " +
                "server would accept it. For the demo's own pages, who built it, where the server names them.");

        auth.MapPost("/sign-in", SignInAsync).AllowAnonymous().Produces<SignInResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Sign in with email and password")
            .WithDescription("Needs noticeAcknowledged true and the noticeVersion the user was shown, both from GET /auth/options: 400 " +
                "notice-not-acknowledged without them, or when the server's notice is another by now, before any credential " +
                "is checked. 401 sign-in-failed for a wrong email or password (counted toward the lockout), and for a temporary " +
                "password whose 7 days have passed. 403 password-change-required, with no session, for an account that must " +
                "set a new password first (a temporary password from an administrator, a reset second factor or, for an account " +
                "without a second factor, a password that is too old or on the list of leaked ones): it sets it " +
                "on the web app's /account/set-password. 403 mfa-required, with no session, for an account that must set up " +
                "two-step sign-in first. " + TooManyTries);

        auth.MapPost("/sign-in/mfa", SecondFactorAsync).AllowAnonymous().Produces<SignInResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Complete sign-in with an authenticator or recovery code")
            .WithDescription("401 sign-in-failed for a wrong or blank code (counted toward the lockout), or when the password step " +
                "is missing or expired. 403 password-change-required, with no session, for an account that must set a new password " +
                "first: it sets it on the web app's /account/set-password. A password that is too old, or on the list of leaked " +
                "ones, is told only after a right code: an authenticator code is then used up, so signing in to the web app takes " +
                "the next one, and a recovery code still works. For any other reason the code is not checked. " + TooManyTries);

        auth.MapPost("/sign-out", SignOutAsync).AllowAnonymous().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Sign out");

        auth.MapGet("/me", GetCurrentUser).Produces<CurrentUserResponse>()
            .WithSummary("Who is signed in, their agency, roles and permissions");

        auth.MapGet("/session", GetSessionAsync).Produces<SessionStatusResponse>()
            .WithSummary("The session's idle lock and end")
            .WithDescription("Whether the session is active or locked for inactivity, when it locks and ends, the server's time to " +
                "time them by, and what an unlock needs. Answered while locked. Never counts as activity.");

        auth.MapPost("/session/activity", RecordActivityAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Report the user's activity")
            .WithDescription("Sent by a page when the user types, clicks, scrolls or touches, at most once a minute: it moves the " +
                "idle lock. 401 session-locked once the session has locked: activity cannot unlock it.");

        auth.MapPost("/reauthenticate", ReauthenticateAsync)
            .Produces<SessionStatusResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Unlock the session, or confirm the password in an open one")
            .WithDescription("The password, and a code from the authenticator app or a recovery code once the session has been " +
                "inactive 30 minutes (unlockNeedsCode). A demo visitor's session sends neither. Unlocks a locked session, or makes " +
                "now the open session's latest authentication, and answers the session's status. 401 sign-in-failed for a wrong " +
                "password or code, which counts toward the lockout; locking the account ends the session (401 unauthenticated). " +
                "400 validation when the password or a needed code is missing. 403 forbidden when the session cannot be " +
                "unlocked at all (canUnlock false): sign out and sign in again. Recorded before it takes effect: 503 " +
                "audit-unavailable when it cannot be, and nothing changes. 429 rate-limited, with nothing checked, after too many " +
                "wrong passwords or codes from the client's address, counted apart from sign-in's. Allowed while the session is locked.");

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

        auth.MapPut("/demo-role", ChangeDemoRoleAsync).Produces<CurrentUserResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Change role in the public demo")
            .WithDescription(DemoRoleApi.Description);

        return auth;
    }

    private static IResult GetAntiforgeryToken(HttpContext http, IAntiforgery antiforgery)
    {
        // Not cached: ApiErrorMiddleware marks every API response no-store.
        var tokens = antiforgery.GetAndStoreTokens(http);
        return TypedResults.Ok(new AntiforgeryTokenResponse(AntiforgeryHeader.Name, tokens.RequestToken!));
    }

    private static IResult GetOptions(IConfiguration configuration, IOptions<SignInSecurityOptions> security, Demo.DemoRoleChoice demoRoles)
    {
        var notice = Demo.DemoSignIn.Notice(security.Value, configuration);
        return TypedResults.Ok(new SignInOptionsResponse(Demo.DemoSignIn.IsOffered(configuration), notice.Text, notice.Version,
            notice.NeedsTick ? SignInOptionsResponse.ByCheckbox : SignInOptionsResponse.BySigningIn, Demo.DemoSignIn.BuiltBy(configuration),
            DemoRoleResponse.Of(demoRoles.Roles)));
    }

    private static async Task<IResult> SignInAsync(
        SignInRequest request,
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IOptions<SignInSecurityOptions> security,
        IConfiguration configuration,
        SignInAuditRecorder audit,
        ActiveAgencySwitcher agencies,
        SignInThrottle throttle)
    {
        // Past the limit of wrong tries from here nothing is read or recorded: the sign-in page's limit, in one count with it
        // (roadmap 1.5 PR 7a, D17; owner, 26 December 2026).
        using var attempt = throttle.Begin(signInManager.Context, SignInTryKind.SignIn, request.Email);
        if (attempt.IsRefused)
            return SignInTryRefusal.Problem(signInManager.Context, attempt);

        // The logon notice first (roadmap 1.5 PR 4, D10; CJIS AC-8): nothing is looked up or checked for a client that does not
        // say its user acknowledged it, or that does not name this text as the one it showed.
        var notice = Demo.DemoSignIn.Notice(security.Value, configuration);
        if (!request.NoticeAcknowledged || !notice.IsVersion(request.NoticeVersion))
        {
            await audit.RecordAnonymousAsync(AuthenticationActions.NoticeNotAcknowledged, "ApiSignIn",
                "Sign-in refused: the notice shown before signing in was not acknowledged.", attemptedName: request.Email);
            return ApiProblems.Problem(StatusCodes.Status400BadRequest, ApiProblems.NoticeNotAcknowledgedCode, "Read the notice first",
                "The notice about using this system was not acknowledged, or it has changed. Reload the page, read the notice, then sign in.");
        }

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

        // Built only where a refusal below needs it (the demo exemption), not for every attempt; so an account whose refusal waits
        // for its code takes no longer to answer than another.
        var needsSecondFactor = !user.TwoFactorEnabled && SignInHostSettings.RequiresSecondFactor(signInManager.Context, security.Value);
        var toldNow = !string.IsNullOrEmpty(user.PasswordChangeRequired)
            && (!user.TwoFactorEnabled || PasswordChangeReasons.ToldBeforeSecondFactor(user.PasswordChangeRequired));
        var principal = toldNow || needsSecondFactor
            ? await signInManager.CreateUserPrincipalAsync(user)
            : null;

        // Roadmap 1.5 (D14): an account that must set a new password first (a temporary password, or a second factor an
        // administrator reset) gets no session here, before any second factor: it sets the password on the web app's
        // /account/set-password, then enrols. The password is checked (and counts toward the lockout) only to decide which
        // refusal to give. Demo accounts are exempt while the demo is on (D16). An account with a second factor whose password is
        // listed or too old is told only after its code, below: the password alone must not tell that much.
        if (toldNow && PasswordChangeReasons.Applying(principal, Demo.DemoSignIn.IsOffered(configuration), DemoEmail(configuration)) is { } reason)
        {
            var check = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (check.Succeeded)
            {
                attempt.GiveBack();
                return await RefuseForNewPasswordAsync(audit, user, reason);
            }
            return ReferenceEquals(check, AuditingSignInManager.TemporaryPasswordExpired) ? TemporaryPasswordExpired() : SignInFailed();
        }

        if (needsSecondFactor
            && !DemoUserMatching.IsExemptAsDemo(principal, Demo.DemoSignIn.IsOffered(configuration), DemoEmail(configuration)))
        {
            // A refused password is recorded by the check itself; an accepted one that still gets no session, here.
            var check = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (check.Succeeded)
            {
                attempt.GiveBack();
                await audit.RecordAsync(AuthenticationActions.SecondFactorNotEnrolled, "ApiSignIn", user,
                    "Sign-in refused: the account must set up two-step sign-in first.");
            }
            return check.Succeeded
                ? ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.MfaRequiredCode, "Two-step sign-in required",
                    $"This account must set up two-step sign-in before it can use the API. Sign in to the web app to set it up ({Middleware.MfaEnforcementMiddleware.EnrollmentPath}).")
                : SignInFailed();
        }

        // lockoutOnFailure: consecutive failures lock the account (CJIS AC-7), as on the sign-in page.
        Microsoft.AspNetCore.Identity.SignInResult result;
        using (AuditingSignInManager.AcknowledgingNotice(notice.Version))
        using (AuditingSignInManager.IssuingNoConfinedSession())
            result = await attempt.WatchAsync(signInManager.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true));

        // The password was right, so the try does not count; the code step has a try of its own.
        if (result.Succeeded || result.RequiresTwoFactor || result is AuditingSignInManager.NewPasswordFirst)
            attempt.GiveBack();

        // No second factor to wait for, and the password is on the banned list or too old (D14).
        if (result is AuditingSignInManager.NewPasswordFirst first)
            return await RefuseForNewPasswordAsync(audit, user, first.Reason);

        if (result.RequiresTwoFactor)
            return TypedResults.Ok(new SignInResponse(SignInResponse.SecondFactorRequired));

        if (result.Succeeded)
            return TypedResults.Ok(new SignInResponse(SignInResponse.SignedIn, await DescribeAsync(user, signInManager, configuration, agencies)));

        return ReferenceEquals(result, AuditingSignInManager.TemporaryPasswordExpired) ? TemporaryPasswordExpired() : SignInFailed();
    }

    private static async Task<IResult> SecondFactorAsync(
        SecondFactorRequest request,
        HttpContext http,
        SignInManager<ApplicationUser> signInManager,
        IConfiguration configuration,
        ILoggerFactory loggers,
        SignInAuditRecorder audit,
        ActiveAgencySwitcher agencies,
        SignInThrottle throttle)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();

        // Before the code is looked at, under the name the password step was counted under.
        using var attempt = throttle.Begin(http, SignInTryKind.SignIn, user?.UserName);
        if (attempt.IsRefused)
            return SignInTryRefusal.Problem(http, attempt);

        if (user is null)
        {
            await ((AuditingSignInManager)signInManager).RecordNoFirstStepAsync("ApiSignIn");
            return ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, SignInAgainTitle,
                "Send your email and password first. The second step must follow within a few minutes.");
        }

        // Roadmap 1.5 (D14): an account that must set a new password gets no session here either, whichever page took its
        // password (the web app's sign-in issues the same second-step cookie). Refused before the code, which is not spent, but
        // for a password that is listed or too old: that is told only once the code was right, below.
        if (PasswordChangeReasons.Applying(await signInManager.CreateUserPrincipalAsync(user),
                Demo.DemoSignIn.IsOffered(configuration), DemoEmail(configuration)) is { } reason
            && PasswordChangeReasons.ToldBeforeSecondFactor(reason))
        {
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return await RefuseForNewPasswordAsync(audit, user, reason);
        }

        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 32)
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorFailed, "ApiSignIn", user,
                "Sign-in refused: the code was blank or too long.");
            return CodeRejected(request.UseRecoveryCode);
        }

        Microsoft.AspNetCore.Identity.SignInResult result;
        using (AuditingSignInManager.IssuingNoConfinedSession())
        {
            result = await attempt.WatchAsync(request.UseRecoveryCode
                ? signInManager.TwoFactorRecoveryCodeSignInAsync(LoginMfaModel.NormalizeRecoveryCode(request.Code))
                : signInManager.TwoFactorAuthenticatorSignInAsync(
                    LoginMfaModel.NormalizeAuthenticatorCode(request.Code), isPersistent: false, rememberClient: false));
        }

        if (result is AuditingSignInManager.NewPasswordFirst first)
        {
            attempt.GiveBack();
            return await RefuseForNewPasswordAsync(audit, user, first.Reason);
        }

        // The code was right, but the account is not as it was at the password step: from the password again, as when that step is over.
        if (result is AuditingSignInManager.AccountChanged)
        {
            attempt.GiveBack();
            return ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, SignInAgainTitle,
                LoginModel.AccountChangedMessage);
        }

        var logger = loggers.CreateLogger(typeof(AuthApiEndpoints));
        if (result.Succeeded)
        {
            attempt.GiveBack();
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

    /// <summary>
    /// The refusal of an account that must set a new password before it may sign in here (roadmap 1.5, D14), with its row. Given
    /// only once every credential it may be told after was right.
    /// </summary>
    private static async Task<IResult> RefuseForNewPasswordAsync(SignInAuditRecorder audit, ApplicationUser user, string reason)
    {
        await audit.RecordAsync(AuthenticationActions.PasswordChangeRequired, "ApiSignIn", user,
            $"Sign-in refused: the account must set a new password first ({reason}).");
        return ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.PasswordChangeRequiredCode, "New password required",
            $"This account must set a new password before it can sign in here. Sign in to the web app to set it ({SetPasswordModel.PagePath}).");
    }

    private static async Task<IResult> GetSessionAsync(ClaimsPrincipal user, SessionReauthenticator sessions, CancellationToken cancellationToken) =>
        await sessions.StatusAsync(user, cancellationToken) is { } status
            ? TypedResults.Ok(Describe(status))
            : ApiProblems.ForStatus(StatusCodes.Status401Unauthorized);

    /// <summary>
    /// Records the user's activity (D4), as one conditional update that decides the lock first. The middleware has already
    /// answered a locked session; one that locks meanwhile is answered here.
    /// </summary>
    private static async Task<IResult> RecordActivityAsync(
        ClaimsPrincipal user, SessionValidator sessions, ISessionStore store, TimeProvider time)
    {
        // Not the request's token: a client that goes away mid-request does not matter to a one-row update.
        var check = await sessions.CheckAsync(user, "SessionActivity", CancellationToken.None);
        if (check.Status == SessionStatus.Open
            && !await store.RecordActivityAsync(check.Session!.Id, time.GetUtcNow().UtcDateTime - check.IdleLock, CancellationToken.None))
        {
            // Nothing recorded: already this instant's activity, or the row locked or ended since the check. Decide again.
            check = await sessions.CheckAsync(user, "SessionActivity", CancellationToken.None);
        }

        return check.Status switch
        {
            SessionStatus.Open => TypedResults.NoContent(),
            SessionStatus.Locked => ApiProblems.SessionLocked(),
            _ => ApiProblems.ForStatus(StatusCodes.Status401Unauthorized),
        };
    }

    private static async Task<IResult> ReauthenticateAsync(
        ReauthenticateRequest request, HttpContext http, ClaimsPrincipal user, SessionReauthenticator sessions, SignInThrottle throttle)
    {
        if (request.Code is { Length: > SecondFactorCodes.MaxLength })
            return ValidationProblem(nameof(ReauthenticateRequest.Code), "That code is too long.");

        // The limit /account/unlock has, and the same count (roadmap 1.5 PR 7a, D17).
        using var attempt = throttle.Begin(http, SignInTryKind.Reauthentication, user.FindFirstValue(ClaimTypes.NameIdentifier));
        if (attempt.IsRefused)
            return SignInTryRefusal.Problem(http, attempt);

        // Not the request's token: once the row is being written, a client that goes away does not stop it halfway.
        var outcome = await attempt.WatchAsync(sessions.ReauthenticateAsync(user, request.Password, request.Code, CancellationToken.None));
        attempt.GiveBackUnlessWrong(outcome);
        return outcome switch
        {
            ReauthenticationOutcome.Unlocked or ReauthenticationOutcome.Reauthenticated =>
                await sessions.StatusAsync(user, CancellationToken.None) is { } status
                    ? TypedResults.Ok(Describe(status))
                    : ApiProblems.ForStatus(StatusCodes.Status401Unauthorized),
            ReauthenticationOutcome.PasswordMissing => ValidationProblem(nameof(ReauthenticateRequest.Password), "Enter your password."),
            ReauthenticationOutcome.CodeRequired => ValidationProblem(nameof(ReauthenticateRequest.Code),
                "Enter the code from your authenticator app, or a recovery code."),
            ReauthenticationOutcome.Refused => ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode,
                "Not accepted", SecondFactorCodes.ReauthenticationRefused(request.Code)),
            ReauthenticationOutcome.CannotUnlock => ApiProblems.Problem(StatusCodes.Status403Forbidden, ApiProblems.ForbiddenCode,
                "Sign in again", "This session cannot be unlocked. Sign out and sign in again."),
            _ => ApiProblems.ForStatus(StatusCodes.Status401Unauthorized),
        };
    }

    private static SessionStatusResponse Describe(SessionLockStatus status) => new(
        status.Locked ? SessionStatusResponse.Locked : SessionStatusResponse.Active,
        status.NowUtc, status.LockAtUtc, status.EndsAtUtc, status.UnlockNeedsCode, status.Demo, status.CanUnlock);

    private static IResult ValidationProblem(string field, string message) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [message] },
        detail: "One or more fields are not valid.",
        title: "Validation failed",
        extensions: new Dictionary<string, object?> { ["code"] = ApiProblems.ValidationCode, ["traceId"] = System.Diagnostics.Activity.Current?.Id });

    private static async Task<IResult> SignOutAsync(SignInManager<ApplicationUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static IResult GetCurrentUser(
        HttpContext http, ClaimsPrincipal user, ICurrentUserContext currentUser, IAgencyRolePermissions roles, IUserAgencyRoles userRoles,
        IAgencyModules modules) =>
        TypedResults.Ok(Describe(user, http.Features.Get<ActiveAgencyFeature>(), currentUser.IsDemoUser, roles, userRoles, modules,
            http.RequestServices));

    /// <summary>
    /// Moves the session to another of the account's agencies (classic B0, D6 to D8) through
    /// <see cref="ActiveAgencySwitcher"/>, which holds every rule: this only answers. Exempt from <c>X-Active-Agency</c>
    /// (<see cref="ApiActiveAgencyFilter"/>), so a page loaded for another agency can still switch.
    /// </summary>
    private static async Task<IResult> SwitchAgencyAsync(
        ActiveAgencyRequest request,
        HttpContext http,
        ClaimsPrincipal user,
        ActiveAgencySwitcher agencies,
        ICurrentUserContext currentUser,
        IAgencyRolePermissions roles,
        IUserAgencyRoles userRoles,
        IAgencyModules modules)
    {
        // A body that names no agency is a malformed request, not a refusal to record (the Contract's 400 validation).
        if (request.AgencyId == Guid.Empty)
        {
            return ValidationProblem(nameof(ActiveAgencyRequest.AgencyId), "Choose an agency.");
        }

        // Not the request's token: once the rows are being written, a client that goes away does not stop the move halfway.
        var result = await agencies.SwitchAsync(user, request.AgencyId, CancellationToken.None);
        return result.Outcome switch
        {
            ActiveAgencySwitchOutcome.Switched or ActiveAgencySwitchOutcome.AlreadyActive =>
                TypedResults.Ok(Describe(user, result.Active, currentUser.IsDemoUser, roles, userRoles, modules, http.RequestServices)),
            ActiveAgencySwitchOutcome.SessionEnded => ApiProblems.ForStatus(StatusCodes.Status401Unauthorized),
            ActiveAgencySwitchOutcome.SessionLocked => ApiProblems.SessionLocked(),
            ActiveAgencySwitchOutcome.ChangedMeanwhile => ApiProblems.Problem(StatusCodes.Status409Conflict,
                ApiProblems.AgencyChangedCode, "Agency changed",
                "The session moved to another agency while this switch was being made, so it did not take effect. Reload to see where the session is."),
            // One body for every reason (D7): not a member, inactive, another jurisdiction's, no agency, Super.
            _ => ApiProblems.NotFound("agency", "account"),
        };
    }

    /// <summary>A demo visitor's change of role (<see cref="DemoRoleApi"/>), answered as a sign-in is.</summary>
    private static Task<IResult> ChangeDemoRoleAsync(
        DemoRoleRequest request, HttpContext http, ClaimsPrincipal user, Demo.DemoEntry demo, SignInThrottle throttle,
        SignInManager<ApplicationUser> signInManager, IConfiguration configuration, ActiveAgencySwitcher agencies, ICurrentUserContext currentUser,
        IAgencyRolePermissions roles, IUserAgencyRoles userRoles, IAgencyModules modules) =>
        DemoRoleApi.ChangeAsync(request, http, user, demo, throttle, async account => account is null
            ? Describe(user, http.Features.Get<ActiveAgencyFeature>(), currentUser.IsDemoUser, roles, userRoles, modules, http.RequestServices)
            : await DescribeAsync(account, signInManager, configuration, agencies));

    /// <summary>The principal the new session cookie carries, described as <c>/me</c> will describe it.</summary>
    private static async Task<CurrentUserResponse> DescribeAsync(
        ApplicationUser user, SignInManager<ApplicationUser> signInManager, IConfiguration configuration, ActiveAgencySwitcher agencies)
    {
        var principal = await signInManager.CreateUserPrincipalAsync(user);
        var services = signInManager.Context.RequestServices;
        // A new session works in the home agency, or where the resolver sends it when it cannot (D3, D4).
        var active = await agencies.NewSessionAsync(user, principal, signInManager.Context.RequestAborted);
        return Describe(principal, active, DemoUserMatching.IsDemoPrincipal(principal, DemoEmail(configuration)),
            services.GetRequiredService<IAgencyRolePermissions>(), services.GetRequiredService<IUserAgencyRoles>(),
            services.GetRequiredService<IAgencyModules>(), services);
    }

    /// <summary>
    /// The one description of a signed-in user, for <c>/me</c>, a sign-in and a switch: everything in the agency the session
    /// works in (<paramref name="active"/>, classic B0, D10, D11), as <see cref="HttpCurrentUserContext"/> decides each
    /// request's permissions, and the roles they hold there (roadmap 1.3R, R12); a jurisdiction-level permission by the user's
    /// own roles and home agency.
    /// </summary>
    private static CurrentUserResponse Describe(
        ClaimsPrincipal user, ActiveAgencyFeature? active, bool isDemo, IAgencyRolePermissions roles, IUserAgencyRoles userRoles,
        IAgencyModules modules, IServiceProvider host)
    {
        // None (Guid.Empty, an account none of whose agencies it may work in now) is reported as null, as for Super.
        var agencyId = active is { AgencyId: var working } && working != Guid.Empty ? working : (Guid?)null;
        var home = GuidClaim(user, "agency") is { } own && own != Guid.Empty ? own : (Guid?)null;
        var held = ActiveAgencyPermissions.RolesOf(userRoles, user, agencyId ?? Guid.Empty);
        bool Holds(string permission) => ActiveAgencyPermissions.IsGranted(roles, userRoles, user, agencyId ?? Guid.Empty, permission);
        return new(
            UserId: GuidClaim(user, ClaimTypes.NameIdentifier) ?? Guid.Empty,
            Email: user.FindFirst(ClaimTypes.Email)?.Value ?? user.FindFirst(ClaimTypes.Name)?.Value,
            DisplayName: user.FindFirst(RecordsUserClaimsPrincipalFactory.FullNameClaimType)?.Value,
            AgencyId: agencyId,
            JurisdictionId: GuidClaim(user, "jurisdiction"),
            Roles: held,
            RoleNames: held.Select(role => roles.NameOf(agencyId ?? Guid.Empty, role)).ToArray(),
            Permissions: Permissions.All.Where(Holds).ToArray(),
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
                .ToArray(),
            SignInSettingsBelowPolicy: SignInSettingsNotice.ToldPermissions.Any(Holds) && SignInSettingsNotice.Concerns(user, host),
            DemoRole: host.GetRequiredService<Demo.DemoRoleChoice>().CurrentOf(user)?.Key);
    }

    private static Guid? GuidClaim(ClaimsPrincipal user, string type) =>
        Guid.TryParse(user.FindFirst(type)?.Value, out var id) ? id : null;

    private static string DemoEmail(IConfiguration configuration) =>
        DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    /// <summary>One answer for every failure, as on the sign-in page, so a caller cannot learn which accounts exist or are locked.</summary>
    private static IResult SignInFailed() =>
        ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Sign-in failed", LoginModel.FailedSignInMessage);

    /// <summary>
    /// A temporary password whose 7 days have passed (D14), told only once it was right: its holder can do nothing with it
    /// but ask for a new one.
    /// </summary>
    private static IResult TemporaryPasswordExpired() =>
        ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Temporary password expired",
            LoginModel.TemporaryPasswordExpiredMessage);

    /// <summary>The second step's refusal when only the password step can go on: the React sign-in screen goes back to it on this title.</summary>
    private const string SignInAgainTitle = "Sign in again";

    private static IResult CodeRejected(bool recovery) =>
        ApiProblems.Problem(StatusCodes.Status401Unauthorized, ApiProblems.SignInFailedCode, "Code not accepted",
            recovery ? "That recovery code is not valid." : SecondFactorCodes.AuthenticatorRefused);
}
