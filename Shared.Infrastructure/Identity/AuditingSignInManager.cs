using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The application's <see cref="SignInManager{TUser}"/>: Identity's own, with every sign-in outcome written to the audit
/// trail (roadmap 1.4, D13, CJIS AU-2 c (1)) and every new session given its own id, the <c>sid</c> claim (D16).
/// </summary>
/// <remarks>
/// <para>
/// Each Identity path, the sign-in page's, the second-factor page's, the demo's and <c>/api/v1/auth</c>'s, reaches the
/// same few methods, so each outcome is recorded once: a refused password in <see cref="CheckPasswordSignInAsync"/>, a
/// user name no account has in <see cref="PasswordSignInAsync(string, string, bool, bool)"/>, a password that needs a
/// second factor in <see cref="PasswordSignInAsync(ApplicationUser, string, bool, bool)"/>, a refused second factor in the
/// <c>TwoFactor…SignInAsync</c> methods, every session issued in <see cref="SignInWithClaimsAsync"/>, and every sign-out
/// in <see cref="SignOutAsync"/>. A sign-out forced by the security-stamp check is recorded as a revoked session.
/// </para>
/// <para>
/// A session is issued only once its row is written (see <see cref="SignInAuditRecorder"/>).
/// </para>
/// </remarks>
public sealed class AuditingSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation,
    SignInAuditRecorder audit)
    : SignInManager<ApplicationUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    /// <summary>The credentials the sign-in in progress presented, so the session it issues says how it began.</summary>
    private static readonly AsyncLocal<string?> CredentialStep = new();

    /// <summary>The principal the security-stamp check is rejecting, while it signs it out.</summary>
    private static readonly AsyncLocal<ClaimsPrincipal?> Revoking = new();

    private const string Password = "a password";
    private const string Authenticator = "a password and an authenticator code";
    private const string RecoveryCode = "a password and a recovery code";
    private const string SecondFactor = "a password and a second factor";

    /// <summary>
    /// True while a sign-in call is in progress. The account-change audit skips what the sign-in rows already cover:
    /// the failed-attempt count, the lockout end and the stamps a sign-in moves.
    /// </summary>
    public static bool IsSigningIn => CredentialStep.Value is not null;

    /// <summary>Marks the sign-out <paramref name="principal"/>'s rejected security-stamp check is about to make.</summary>
    internal static IDisposable RevokingSession(ClaimsPrincipal? principal)
    {
        var previous = Revoking.Value;
        Revoking.Value = principal;
        return new Restore(() => Revoking.Value = previous);
    }

    public override async Task<SignInResult> PasswordSignInAsync(
        string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        // Identity's own steps, with the unknown user recorded: its base method returns Failed without a word.
        var user = await UserManager.FindByNameAsync(userName);
        if (user is null)
        {
            await audit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "PasswordSignIn",
                "Sign-in refused: no account has that user name.", attemptedName: userName);
            return SignInResult.Failed;
        }

        return await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
    }

    public override async Task<SignInResult> PasswordSignInAsync(
        ApplicationUser user, string password, bool isPersistent, bool lockoutOnFailure)
    {
        CredentialStep.Value = Password;
        var result = await base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
        if (result.RequiresTwoFactor)
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorRequired, "PasswordSignIn", user,
                "Password accepted; a second factor is required.");
        }
        return result;
    }

    public override async Task<SignInResult> CheckPasswordSignInAsync(ApplicationUser user, string password, bool lockoutOnFailure)
    {
        // Called by PasswordSignInAsync, and by itself where a caller only checks the password (the API's enrolment check).
        CredentialStep.Value ??= Password;
        var wasLockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);
        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
        if (!result.Succeeded)
            await RecordRefusalAsync(user, result, wasLockedOut, "CheckPasswordSignIn", "wrong password");
        return result;
    }

    public override async Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient)
    {
        CredentialStep.Value = Authenticator;
        return await SecondStepAsync("TwoFactorAuthenticatorSignIn", "the authenticator code was wrong",
            () => base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient));
    }

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        CredentialStep.Value = RecoveryCode;
        return await SecondStepAsync("TwoFactorRecoveryCodeSignIn", "the recovery code was wrong",
            () => base.TwoFactorRecoveryCodeSignInAsync(recoveryCode));
    }

    public override async Task<SignInResult> TwoFactorSignInAsync(string provider, string code, bool isPersistent, bool rememberClient)
    {
        CredentialStep.Value = SecondFactor;
        return await SecondStepAsync("TwoFactorSignIn", "the second factor was wrong",
            () => base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));
    }

    /// <summary>
    /// Every session Identity issues comes through here. A new one gets a new <c>sid</c>; the same user's cookie issued
    /// again outside a sign-in (a second factor enrolled or reset) keeps the one it has (D16).
    /// </summary>
    public override async Task SignInWithClaimsAsync(
        ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var current = Context.User;
        var sameUser = CredentialStep.Value is null
            && current.Identity?.IsAuthenticated == true
            && string.Equals(UserManager.GetUserId(current), user.Id, StringComparison.Ordinal);
        var sessionId = (sameUser ? current.FindFirstValue(AuditClaims.SessionId) : null) ?? SignInAuditRecorder.NewSessionId();

        if (sameUser)
        {
            await audit.RecordAsync(AuthenticationActions.SessionReissued, "SignInWithClaims", user,
                "Session issued again for the same sign-in.", sessionId, issuesSession: true);
        }
        else
        {
            var how = CredentialStep.Value is { } step ? $"Signed in with {step}." : "Signed in without a password.";
            await audit.RecordAsync(AuthenticationActions.SignIn, "SignInWithClaims", user, how, sessionId, issuesSession: true);
        }

        var claims = additionalClaims.Where(c => c.Type != AuditClaims.SessionId).Append(new Claim(AuditClaims.SessionId, sessionId));
        await base.SignInWithClaimsAsync(user, authenticationProperties, claims);
    }

    public override async Task SignOutAsync()
    {
        var revoked = Revoking.Value;
        var principal = revoked ?? Context.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            await (revoked is not null
                ? audit.RecordAsync(AuthenticationActions.SessionRevoked, "SecurityStampValidation", principal,
                    "Session ended by the server: the account changed, or can no longer sign in.")
                : audit.RecordAsync(AuthenticationActions.SignOut, "SignOut", principal, "Signed out."));
        }

        await base.SignOutAsync();
    }

    private async Task<SignInResult> SecondStepAsync(string step, string wrong, Func<Task<SignInResult>> signIn)
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        var wasLockedOut = user is not null && UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);
        var result = await signIn();
        if (result.Succeeded)
            return result;

        if (user is null)
        {
            await audit.RecordAnonymousAsync(AuthenticationActions.SecondFactorFailed, step,
                "Sign-in refused: the second step came after the first had expired.");
        }
        else
        {
            await RecordRefusalAsync(user, result, wasLockedOut, step, wrong);
        }
        return result;
    }

    private Task RecordRefusalAsync(ApplicationUser user, SignInResult result, bool wasLockedOut, string step, string wrong)
    {
        var secondStep = step != "CheckPasswordSignIn";
        var (action, message) = result switch
        {
            { IsLockedOut: true } when wasLockedOut => (AuthenticationActions.LockedOut, "Sign-in refused: the account is locked out."),
            { IsLockedOut: true } => (AuthenticationActions.LockedOut, $"Sign-in refused: {wrong}, and the account is now locked out."),
            { IsNotAllowed: true } => (AuthenticationActions.NotAllowed, "Sign-in refused: the account may not sign in (deactivated)."),
            _ => (secondStep ? AuthenticationActions.SecondFactorFailed : AuthenticationActions.SignInFailed, $"Sign-in refused: {wrong}."),
        };
        return audit.RecordAsync(action, step, user, message);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
