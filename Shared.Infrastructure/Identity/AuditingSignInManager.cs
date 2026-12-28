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
/// A session is issued only once its audit row (see <see cref="SignInAuditRecorder"/>) and its server-side record
/// (<see cref="UserSession"/>, roadmap 1.5 D1) are written. Signing out, revocation and a new sign-in in the same browser
/// end that record, so no copy of the cookie works afterwards (D2); each ending writes the session's one end row (D21).
/// </para>
/// <para>
/// A password that signs in is compared again with the banned list at the first step, and with its age, once the sign-in is
/// done, before its session is issued (<see cref="PasswordRecheck"/>, D14). One that may not go on being used gives the session
/// the claim that confines it to setting a new one, or, for a caller that issues no such session
/// (<see cref="IssuingNoConfinedSession"/>), ends the sign-in as <see cref="NewPasswordFirst"/>.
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
    SignInAuditRecorder audit,
    ISessionStore sessions,
    AccountCheckGate gate,
    PasswordRecheck rechecks,
    TimeProvider clock)
    : SignInManager<ApplicationUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    /// <summary>The credentials the sign-in in progress presented, so the session it issues says how it began.</summary>
    private static readonly AsyncLocal<string?> CredentialStep = new();

    /// <summary>The principal the security-stamp check is rejecting, while it signs it out.</summary>
    private static readonly AsyncLocal<ClaimsPrincipal?> Revoking = new();

    /// <summary>
    /// The authentication method the demo's passwordless sign-in names, so its session is recorded as a new one even in a
    /// browser already signed in to the shared demo account.
    /// </summary>
    public const string DemoAuthenticationMethod = "demo";

    /// <summary>
    /// The sessions with no server-side row already recorded as revoked, so a stale cookie sent again and again (a client
    /// that ignores the deletion) writes one row, not one per request. Kept for the cookie's lifetime, in this process. A
    /// session with a row needs none of this: ending the row is the once-only step (<see cref="ISessionStore.EndAsync"/>).
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> RevokedSessions = new();
    private static readonly TimeSpan RevokedSessionMemory = TimeSpan.FromHours(9);
    private const int MaxRevokedSessions = 10_000;

    /// <summary>
    /// The <c>EventType</c> of every row a re-authentication writes, its refusals included (roadmap 1.5 PR 3a, D21): an
    /// unlock or a re-authentication through <c>/account/unlock</c> or <c>POST /api/v1/auth/reauthenticate</c>.
    /// </summary>
    public const string ReauthenticateStep = "Reauthenticate";

    /// <summary>The credential step of a re-authentication: not a sign-in, but its checks count as one's (D5, D21).</summary>
    private const string Reauthentication = "a re-authentication";

    /// <summary>
    /// The <c>EventType</c> of the rows a user's own password change writes (roadmap 1.5, D15): its current-password check's
    /// refusals, the end row of each other session it ends, and an expired temporary password's refusal.
    /// </summary>
    public const string SetPasswordStep = "SetPassword";

    /// <summary>The credential step of a password change's current-password check: its failures count as a sign-in's (D15).</summary>
    private const string PasswordChange = "a password change";

    /// <summary>
    /// The refusal of a temporary password that has expired (roadmap 1.5, D14), given only once the password was right: it is
    /// <see cref="SignInResult.IsNotAllowed"/>, so a caller that does not know it refuses it as it refuses a deactivated
    /// account, and a caller that does tells the user to ask an administrator for a new one.
    /// </summary>
    public static readonly SignInResult TemporaryPasswordExpired = new ExpiredTemporaryPassword();

    private sealed class ExpiredTemporaryPassword : SignInResult
    {
        public ExpiredTemporaryPassword() => IsNotAllowed = true;
    }

    /// <summary>
    /// A sign-in whose credentials were right, given no session because its account must set a new password first (D14), for a
    /// caller that asked for that (<see cref="IssuingNoConfinedSession"/>). It is <see cref="SignInResult.IsNotAllowed"/>, so a
    /// caller that does not know it refuses it.
    /// </summary>
    public sealed class NewPasswordFirst : SignInResult
    {
        internal NewPasswordFirst(string reason)
        {
            Reason = reason;
            IsNotAllowed = true;
        }

        /// <summary>Why (<see cref="PasswordChangeReasons"/>).</summary>
        public string Reason { get; }
    }

    /// <summary>True while the caller wants no session for an account that must set a new password first.</summary>
    private static readonly AsyncLocal<bool> NoConfinedSession = new();

    /// <summary>
    /// Marks the sign-in step the caller is about to make as one that gives no session to an account that must set a new password
    /// first, which it ends as <see cref="NewPasswordFirst"/> (the API's, D14). Without it the session is issued, confined to
    /// <c>/account/set-password</c>.
    /// </summary>
    public static IDisposable IssuingNoConfinedSession()
    {
        var previous = NoConfinedSession.Value;
        NoConfinedSession.Value = true;
        return new Restore(() => NoConfinedSession.Value = previous);
    }

    /// <summary>True while <see cref="PasswordSignInAsync(ApplicationUser, string, bool, bool)"/> runs: a sign-in, not a check alone.</summary>
    private bool _signingIn;

    /// <summary>Whether the password of the sign-in in progress was on the banned list, for the end of the sign-in.</summary>
    private bool _listed;

    /// <summary>Why the sign-in in progress was given no session (<see cref="NewPasswordFirst"/>).</summary>
    private string? _newPasswordFirst;

    /// <summary>The sign-in in progress was given no session, because the account changed while it was made (<see cref="AccountChanged"/>).</summary>
    private bool _accountChanged;

    /// <summary>
    /// A sign-in whose credentials were right when they were checked, of an account whose password, sign-in or access was changed
    /// before its session was issued: it starts again. A caller that does not know it refuses it as wrong ones are.
    /// </summary>
    public sealed class AccountChanged : SignInResult
    {
        internal AccountChanged()
        {
        }
    }

    /// <summary>True while the cookie is issued again in the session where its user has just changed the password (D15).</summary>
    private static readonly AsyncLocal<bool> PasswordJustChanged = new();

    /// <summary>How many other sessions the password change ended (null: they could not be ended), for its re-issue row.</summary>
    private static readonly AsyncLocal<int?> OtherSessionsEnded = new();

    private const string Password = "a password";
    private const string Authenticator = "a password and an authenticator code";
    private const string RecoveryCode = "a password and a recovery code";
    private const string SecondFactor = "a password and a second factor";

    /// <summary>The session's <see cref="UserSession.AuthenticationMethods"/> for the credentials a sign-in presented.</summary>
    private static string MethodsOf(string? step, bool demo) => step switch
    {
        Password => SessionMethods.Password,
        Authenticator => $"{SessionMethods.Password} {SessionMethods.Authenticator}",
        RecoveryCode => $"{SessionMethods.Password} {SessionMethods.RecoveryCode}",
        SecondFactor => $"{SessionMethods.Password} {SessionMethods.SecondFactor}",
        _ => demo ? SessionMethods.Demo : SessionMethods.None,
    };

    /// <summary>
    /// True while a sign-in call is in progress. The account-change audit skips what the sign-in rows already cover:
    /// the failed-attempt count, the lockout end and the stamps a sign-in moves.
    /// </summary>
    public static bool IsSigningIn => CredentialStep.Value is not null;

    /// <summary>Why the server, not the user, is ending the current session, while it signs it out.</summary>
    private static readonly AsyncLocal<string?> EndedBecause = new();

    /// <summary>Marks the sign-out <paramref name="principal"/>'s rejected security-stamp check is about to make.</summary>
    internal static IDisposable RevokingSession(ClaimsPrincipal? principal)
    {
        var previous = Revoking.Value;
        Revoking.Value = principal;
        return new Restore(() => Revoking.Value = previous);
    }

    /// <summary>
    /// Marks the sign-out the caller is about to make as the server ending the session, for <paramref name="reason"/>
    /// ("the second factor was not presented in this session"), so its row is not read as the user signing out.
    /// </summary>
    public static IDisposable EndingSession(string reason)
    {
        var previous = EndedBecause.Value;
        EndedBecause.Value = reason;
        return new Restore(() => EndedBecause.Value = previous);
    }

    /// <summary>The logon notice the sign-in in progress acknowledged (<see cref="LogonNotice.Version"/>).</summary>
    private static readonly AsyncLocal<string?> AcknowledgedNotice = new();

    /// <summary>
    /// Marks the sign-in step the caller is about to make as the one that acknowledged the logon notice
    /// <paramref name="version"/> (roadmap 1.5 PR 4, D10; CJIS AC-8), so its row names it: <c>SecondFactorRequired</c> when a
    /// code follows, otherwise <c>SignIn</c>. The second step has its own request, and its row names none.
    /// </summary>
    public static IDisposable AcknowledgingNotice(string version)
    {
        var previous = AcknowledgedNotice.Value;
        AcknowledgedNotice.Value = version;
        return new Restore(() => AcknowledgedNotice.Value = previous);
    }

    /// <summary>
    /// When the session of a demo visitor who is changing role began, while they do: their session in the other role takes that
    /// one's place, its limit included.
    /// </summary>
    private static readonly AsyncLocal<DateTime?> DemoRoleChange = new();

    /// <summary>
    /// Marks the demo sign-in the caller is about to make as a visitor changing role in the demo they are in, so its rows say so. No
    /// notice is named, as none is on the way in: a visitor is asked to acknowledge nothing. The new session counts from
    /// <paramref name="signedInUtc"/>, when they came in, so changing role does not put off its end.
    /// </summary>
    public static IDisposable ChangingDemoRole(DateTime signedInUtc)
    {
        var previous = DemoRoleChange.Value;
        DemoRoleChange.Value = signedInUtc;
        return new Restore(() => DemoRoleChange.Value = previous);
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
        SignInResult result;
        (_signingIn, _listed) = (true, false);
        try
        {
            result = await base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
        }
        finally
        {
            _signingIn = false;
        }
        if (result.RequiresTwoFactor)
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorRequired, "PasswordSignIn", user,
                "Password accepted; a second factor is required.", noticeVersion: AcknowledgedNotice.Value);
        }
        return await OutcomeAsync(result, user, AuthenticationActions.SignInFailed, "PasswordSignIn");
    }

    /// <summary>
    /// <paramref name="result"/>, or why the sign-in it accepted got no session: <see cref="NewPasswordFirst"/>, whose row its caller
    /// writes, or <see cref="AccountChanged"/>, recorded here as <paramref name="refused"/>.
    /// </summary>
    private async Task<SignInResult> OutcomeAsync(SignInResult result, ApplicationUser user, string refused, string step)
    {
        var (reason, changed) = (_newPasswordFirst, _accountChanged);
        (_newPasswordFirst, _accountChanged) = (null, false);
        if (!result.Succeeded)
            return result;
        if (changed)
        {
            await audit.RecordAsync(refused, step, user, FirstStepOutdated);
            return new AccountChanged();
        }
        return reason is not null ? new NewPasswordFirst(reason) : result;
    }

    /// <summary>
    /// The check's turn at <paramref name="user"/>'s account (roadmap 1.5 PR 7a), which is read again once it comes, so every wrong try
    /// counts and the sixth finds the account locked, however many are sent at once. Held until the check's outcome is saved. None
    /// for an account that never locks (the shared demo account): there is no count to keep.
    /// </summary>
    private async Task<IDisposable?> TurnAsync(ApplicationUser user)
    {
        if (!user.LockoutEnabled)
            return null;
        var turn = await gate.EnterAsync(user.Id, Context.RequestAborted);
        try
        {
            await ((AuditingUserManager)UserManager).ReadAgainAsync(user);
            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    public override async Task<SignInResult> CheckPasswordSignInAsync(ApplicationUser user, string password, bool lockoutOnFailure)
    {
        var result = await CheckPasswordInTurnAsync(user, password, lockoutOnFailure);

        // Roadmap 1.5 (D14): the only moment the password is in hand. Told once the sign-in is done, not here (RequireAsync); a
        // second step's cookie, issued next, carries the outcome to it. After the account's turn: the range check may wait.
        if (result.Succeeded && _signingIn)
        {
            _listed = await rechecks.IsListedAsync(user, password);
            PasswordRecheck.Remember(Context, user, _listed);
        }
        return result;
    }

    private async Task<SignInResult> CheckPasswordInTurnAsync(ApplicationUser user, string password, bool lockoutOnFailure)
    {
        // Called by PasswordSignInAsync, and by itself where a caller only checks the password (the API's enrolment check).
        CredentialStep.Value ??= Password;
        using var turn = await TurnAsync(user);
        var wasLockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);
        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
        if (!result.Succeeded)
        {
            await RecordRefusalAsync(user, result, wasLockedOut, "CheckPasswordSignIn", "wrong password");
            return result;
        }

        // Roadmap 1.5 (D14): a temporary password works for its lifetime only. Told only once the password was right, so a
        // guesser learns nothing a wrong password would not tell them, and the holder learns to ask for a new one.
        if (TemporaryPasswords.HasExpired(user, clock.GetUtcNow().UtcDateTime))
        {
            await audit.RecordAsync(AuthenticationActions.NotAllowed, "CheckPasswordSignIn", user,
                "Sign-in refused: the temporary password has expired; an administrator must reset it.");
            return TemporaryPasswordExpired;
        }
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
        // Read first: the second step's cookie may be gone by the time the session's row fails.
        var user = await GetTwoFactorAuthenticationUserAsync();
        try
        {
            var result = await SecondStepAsync("TwoFactorRecoveryCodeSignIn", "the recovery code was wrong",
                () => RecoveryCodeSignInAsync(user, recoveryCode));
            // Right, but no session: its user signs in again, where the new password is set or with the one the account has now.
            if (result is NewPasswordFirst or AccountChanged && user is not null)
                await GiveBackAsync(user);
            return result;
        }
        catch (AuditUnavailableException) when (user is not null)
        {
            await GiveBackAsync(user);
            throw;
        }

        // Identity redeems the code before it issues the session, and no session was issued: give the code back, or a user on
        // their last code could not sign in until an administrator reset their authenticator.
        async Task GiveBackAsync(ApplicationUser account)
        {
            try
            {
                await RestoreRecoveryCodeAsync(account, recoveryCode);
            }
            catch (Exception exception)
            {
                // The sign-in is still refused for its own reason (its audit row, 503 on the API), not for this.
                Logger.LogError(exception, "A recovery code could not be given back after its sign-in was refused.");
            }
        }
    }

    /// <summary>
    /// Identity's recovery-code sign-in, with what its authenticator sign-in does and it does not (roadmap 1.5 PR 5a, D12; CJIS
    /// AC-7): an account locked out, or deactivated since its password was accepted, is refused before the code is looked at,
    /// and a wrong code counts toward the lockout.
    /// </summary>
    private async Task<SignInResult> RecoveryCodeSignInAsync(ApplicationUser? user, string recoveryCode)
    {
        if (user is null)
            return await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode);

        if (await PreSignInCheck(user) is { } refused)
            return refused;

        var result = await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode);
        if (result.Succeeded || !UserManager.SupportsUserLockout)
            return result;

        await UserManager.AccessFailedAsync(user);
        return await UserManager.IsLockedOutAsync(user) ? await LockedOut(user) : result;
    }

    /// <summary>
    /// Puts a recovery code back among the account's unused ones (Identity keeps them as one token), unless they are no longer
    /// those its use left: another set, which the user made or an administrator's reset led to, replaced this code too, and
    /// writing the ones known here would bring the old set back and end the new. One that comes after this look changes the
    /// account's concurrency stamp, so the save is refused.
    /// </summary>
    internal async Task RestoreRecoveryCodeAsync(ApplicationUser user, string recoveryCode)
    {
        const string store = "[AspNetUserStore]", codes = "RecoveryCodes";
        var left = await UserManager.GetAuthenticationTokenAsync(user, store, codes);
        var stored = await ((AuditingUserManager)UserManager).StoredTokenAsync(user, store, codes);
        if (!string.Equals(stored, left, StringComparison.Ordinal))
        {
            Logger.LogWarning("A recovery code of user {UserId} was not given back: the account's codes were replaced meanwhile.", user.Id);
            return;
        }
        var list = (left ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (list.Contains(recoveryCode, StringComparer.Ordinal))
            return;
        list.Add(recoveryCode);
        var result = await UserManager.SetAuthenticationTokenAsync(user, store, codes, string.Join(';', list));
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Code)));
    }

    public override async Task<SignInResult> TwoFactorSignInAsync(string provider, string code, bool isPersistent, bool rememberClient)
    {
        CredentialStep.Value = SecondFactor;
        return await SecondStepAsync("TwoFactorSignIn", "the second factor was wrong",
            () => base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));
    }

    /// <summary>
    /// Every session Identity issues comes through here. A new one gets a new <c>sid</c> and its server-side row (roadmap
    /// 1.5, D1), and ends the session it replaces in this browser; the same user's cookie issued again outside a sign-in (a
    /// second factor enrolled or reset) keeps the id it has (1.4, D16) and its row. No cookie is issued unless both the row
    /// and the audit row are written. A sign-in with a password learns here, its second factor done, whether that password must
    /// be replaced first (D14).
    /// </summary>
    public override async Task SignInWithClaimsAsync(
        ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        additionalClaims = additionalClaims.ToList();
        var current = Context.User;
        var demo = additionalClaims.Any(c => c.Type == ClaimTypes.AuthenticationMethod && c.Value == DemoAuthenticationMethod);
        var currentSession = current.Identity?.IsAuthenticated == true ? current.FindFirstValue(AuditClaims.SessionId) : null;
        var sameUser = CredentialStep.Value is null && !demo
            && current.Identity?.IsAuthenticated == true
            && string.Equals(UserManager.GetUserId(current), user.Id, StringComparison.Ordinal);
        var sessionId = (sameUser ? currentSession : null) ?? SignInAuditRecorder.NewSessionId();
        var attribution = await audit.AttributionAsync(user);

        if (sameUser)
        {
            // Issued again after a second factor was enrolled (the session gains one) or reset (it loses it).
            var hadSecondFactor = SignInSecurityOptions.IsMultiFactorSession(current);
            var hasSecondFactor = additionalClaims.Any(c =>
                c.Type == SignInSecurityOptions.AmrClaimType && c.Value == SignInSecurityOptions.MfaAmrValue);
            var passwordChanged = PasswordJustChanged.Value;
            if (await ReissueSessionAsync(sessionId, hadSecondFactor, hasSecondFactor, passwordChanged) is not { } before)
            {
                // The session ended while this request ran (signed out in another tab, revoked): nothing to issue again.
                Logger.LogWarning("A session was not issued again because the server no longer holds it open.");
                return;
            }

            var message = (hadSecondFactor, hasSecondFactor) switch
            {
                _ when passwordChanged => "Session issued again for the same sign-in, after its user changed the password; "
                    + (OtherSessionsEnded.Value switch
                    {
                        null => "the account's other sessions could not be ended at once (its new security stamp ends them).",
                        1 => "1 other session of the account ended.",
                        var n => $"{n} other sessions of the account ended.",
                    }),
                (false, true) => "Session issued again for the same sign-in, now with a second factor.",
                (true, false) => "Session issued again for the same sign-in, now without a second factor.",
                _ => "Session issued again for the same sign-in.",
            };
            try
            {
                await audit.RecordAsync(AuthenticationActions.SessionReissued, "SignInWithClaims", user, attribution, message, sessionId, issuesSession: true);
            }
            catch (AuditUnavailableException)
            {
                // No cookie is issued, so the row goes back to the factors and time the session's cookie still says.
                try
                {
                    await sessions.AuthenticatedAsync(sessionId, before.AuthenticationMethods, before.LastAuthenticatedUtc);
                }
                catch (Exception exception)
                {
                    Logger.LogError(exception, "A session's record could not be put back after its re-issue was refused.");
                }
                throw;
            }
        }
        else
        {
            // Before the session, so its cookie carries the reason and confines it from the first request.
            if (CredentialStep.Value is not null && !demo)
            {
                string? reason;
                try
                {
                    reason = await RequireNewPasswordAsync(user);
                }
                catch (PasswordRecheck.AccountChangedException)
                {
                    _accountChanged = true;
                    return;
                }
                if (reason is not null && NoConfinedSession.Value)
                {
                    _newPasswordFirst = reason;
                    return;
                }
            }

            await CreateSessionAsync(user, sessionId, attribution, MethodsOf(CredentialStep.Value, demo));
            var how = CredentialStep.Value is { } step ? $"Signed in with {step}."
                : demo && DemoRoleChange.Value is not null ? "Signed in to the demo without a password: the visitor changed role."
                : demo ? "Signed in to the demo without a password."
                : "Signed in without a password.";
            try
            {
                await audit.RecordAsync(AuthenticationActions.SignIn, "SignInWithClaims", user, attribution, how, sessionId, issuesSession: true,
                    AcknowledgedNotice.Value);
            }
            catch (AuditUnavailableException)
            {
                // No cookie is issued, so the row written for it ends at once rather than wait for its limit.
                await EndQuietlyAsync(sessionId, SessionEndReasons.Revoked);
                throw;
            }

            // A new sign-in over another session in this browser ends that one (roadmap 1.5, D21): its cookie is replaced
            // here, and no copy of it works afterwards.
            if (currentSession is not null && !string.Equals(currentSession, sessionId, StringComparison.Ordinal))
                await ReplaceAsync(current, currentSession);
        }

        var claims = additionalClaims.Where(c => c.Type != AuditClaims.SessionId).Append(new Claim(AuditClaims.SessionId, sessionId));
        await base.SignInWithClaimsAsync(user, authenticationProperties, claims);
    }

    /// <summary>
    /// Why the account signing in must set a new password first (<see cref="PasswordRecheck.RequireAsync"/>), or null. An answer
    /// that cannot be had (the agency's setting is in the records database) refuses the sign-in as a session's row that cannot
    /// be written does, so a recovery code used for it is given back.
    /// </summary>
    private async Task<string?> RequireNewPasswordAsync(ApplicationUser user)
    {
        try
        {
            return await rechecks.RequireAsync(user, _listed);
        }
        catch (Exception exception) when (exception is not (AuditUnavailableException or PasswordRecheck.AccountChangedException))
        {
            Logger.LogError(exception, "Whether user {UserId} must set a new password could not be decided, so no session was issued.", user.Id);
            throw new AuditUnavailableException("Your account could not be checked, so you were not signed in. Try again in a moment.");
        }
    }

    /// <summary>
    /// Writes a new session's row, before its cookie (D1). A row that cannot be written refuses the sign-in as an audit
    /// row does (<see cref="AuditUnavailableException"/>): a session the server holds no record of could not be ended.
    /// </summary>
    private async Task CreateSessionAsync(ApplicationUser user, string sessionId, (Guid Jurisdiction, Guid Agency)? attribution, string methods)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            await sessions.CreateAsync(new UserSession
            {
                Id = sessionId,
                UserId = user.Id,
                AgencyId = attribution?.Agency,
                JurisdictionId = attribution?.Jurisdiction,
                AuthenticationMethods = methods,
                SignedInUtc = DemoRoleChange.Value ?? now,
                LastAuthenticatedUtc = now,
                LastActivityUtc = now,
            });
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "The session's record could not be written, so no session was issued.");
            throw new AuditUnavailableException(exception);
        }
    }

    /// <summary>
    /// Keeps the open session's row for its cookie issued again, its methods following the factor it gained or lost. A password
    /// just changed is a re-authentication, since the change takes the current one. An authenticator just enrolled is not (PR 7b,
    /// D19): the page that enrolls one asks for no password, so it would open the administrator changes to whoever sits down at
    /// an unlocked session. Returns the session as it was before, or null when it is not open.
    /// </summary>
    private async Task<SessionState?> ReissueSessionAsync(string sessionId, bool hadSecondFactor, bool hasSecondFactor, bool passwordChanged)
    {
        var session = await sessions.FindAsync(sessionId);
        if (session is null || session.Ended)
            return null;

        var methods = session.AuthenticationMethods.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        // The user has just proved the current password and set a new one (D15, IA-11): the session's latest authentication.
        DateTime? authenticatedUtc = passwordChanged ? clock.GetUtcNow().UtcDateTime : null;
        if (hasSecondFactor && !hadSecondFactor)
        {
            if (!methods.Contains(SessionMethods.Authenticator, StringComparer.Ordinal))
                methods.Add(SessionMethods.Authenticator);
        }
        else if (hadSecondFactor && !hasSecondFactor)
        {
            methods.RemoveAll(m => m is SessionMethods.Authenticator or SessionMethods.RecoveryCode or SessionMethods.SecondFactor);
        }

        return await sessions.AuthenticatedAsync(sessionId, string.Join(' ', methods), authenticatedUtc) ? session : null;
    }

    /// <summary>Ends the session <paramref name="previous"/> held in this browser, with its end row, once (D21).</summary>
    private async Task ReplaceAsync(ClaimsPrincipal previous, string previousSession)
    {
        try
        {
            var changedRole = DemoRoleChange.Value is not null;
            if (await sessions.EndAsync(previousSession, changedRole ? SessionEndReasons.DemoRoleChanged : SessionEndReasons.Replaced))
                await audit.RecordAsync(AuthenticationActions.SessionReplaced, "SignInWithClaims", previous,
                    changedRole
                        ? "Session ended: the demo visitor changed role, and a session in the other role took its place."
                        : "Session ended: a new sign-in in the same browser took its place.");
        }
        catch (Exception exception)
        {
            // The new session stands; the old cookie is overwritten in this browser either way.
            Logger.LogError(exception, "The session a new sign-in replaced could not be ended.");
        }
    }

    private async Task EndQuietlyAsync(string sessionId, string reason)
    {
        try
        {
            await sessions.EndAsync(sessionId, reason);
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "A session's record could not be ended after its sign-in was refused.");
        }
    }

    public override async Task SignOutAsync()
    {
        var revoked = Revoking.Value;
        var principal = revoked ?? Context.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            if (revoked is null && EndedBecause.Value is { } reason)
            {
                var ending = await EndAsync(principal, SessionEndReasons.Revoked);
                if (ending is not SessionEnding.AlreadyEnded)
                    await audit.RecordAsync(AuthenticationActions.SessionRevoked, "SignOut", principal,
                        $"Session ended by the server: {reason}.{NotEnded(ending)}");
            }
            else if (revoked is null)
            {
                var ending = await EndAsync(principal, SessionEndReasons.SignOut);
                if (ending is not SessionEnding.AlreadyEnded)
                    await audit.RecordAsync(AuthenticationActions.SignOut, "SignOut", principal, $"Signed out.{NotEnded(ending)}");
            }
            else
            {
                var ending = await EndAsync(principal, SessionEndReasons.Revoked);
                if (ending switch
                    {
                        SessionEnding.Ended or SessionEnding.Failed => true,
                        SessionEnding.NoRecord => FirstRefusal(principal),
                        _ => false,
                    })
                {
                    await audit.RecordAsync(AuthenticationActions.SessionRevoked, "SecurityStampValidation", principal,
                        $"Session ended by the server: the account changed, or can no longer sign in.{NotEnded(ending)}");
                }
            }
        }

        await base.SignOutAsync();
    }

    private enum SessionEnding
    {
        /// <summary>This call ended the session's row: it writes the end row.</summary>
        Ended,

        /// <summary>The row had already ended, and its end row was written then.</summary>
        AlreadyEnded,

        /// <summary>The server holds no row for the session (no id, or none written).</summary>
        NoRecord,

        /// <summary>The row could not be reached: the cookie still goes, and the row says the record is still open.</summary>
        Failed,
    }

    /// <summary>What the end row adds when the session's record could not be ended, so it never claims more than happened.</summary>
    private static string NotEnded(SessionEnding ending) => ending == SessionEnding.Failed
        ? " The server could not end its record, so a copy of its cookie works until the record ends."
        : string.Empty;

    /// <summary>
    /// Ends <paramref name="principal"/>'s session row for <paramref name="reason"/>. A sign-out still signs out when the
    /// row cannot be reached: the browser's cookie goes, and the failure is logged (an alert once 1.4 PR 5e's exist).
    /// </summary>
    private async Task<SessionEnding> EndAsync(ClaimsPrincipal principal, string reason)
    {
        if (principal.FindFirstValue(AuditClaims.SessionId) is not { } sessionId)
            return SessionEnding.NoRecord;
        try
        {
            if (await sessions.EndAsync(sessionId, reason))
                return SessionEnding.Ended;
            return await sessions.FindAsync(sessionId) is null ? SessionEnding.NoRecord : SessionEnding.AlreadyEnded;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "A session's record could not be ended; its cookie is deleted all the same.");
            return SessionEnding.Failed;
        }
    }

    /// <summary>
    /// True the first time a session with no server-side row is refused here, keyed by its id (or, with no id, by its
    /// user), so a client that keeps sending the cookie writes one row.
    /// </summary>
    internal static bool FirstRefusal(ClaimsPrincipal principal)
    {
        var key = principal.FindFirstValue(AuditClaims.SessionId) is { } sid
            ? $"sid:{sid}"
            : $"user:{principal.FindFirstValue(ClaimTypes.NameIdentifier)}";
        var now = DateTime.UtcNow;
        if (RevokedSessions.Count >= MaxRevokedSessions)
        {
            foreach (var old in RevokedSessions.Where(e => now - e.Value > RevokedSessionMemory).Select(e => e.Key).ToList())
                RevokedSessions.TryRemove(old, out _);
        }

        // Atomic: of two requests with the same stale cookie at once, only one writes the row.
        if (RevokedSessions.TryAdd(key, now))
            return true;
        return RevokedSessions.TryGetValue(key, out var at) && now - at > RevokedSessionMemory
            && RevokedSessions.TryUpdate(key, now, at);
    }

    /// <summary>
    /// Checks the credentials of a re-authentication in <paramref name="session"/> (roadmap 1.5 PR 3a, D5, D19): the password,
    /// and the authenticator or recovery code in <paramref name="code"/> when one is given (the caller decides when it is
    /// required). Runs in the credential scope (<see cref="IsSigningIn"/>), so a wrong password or code counts toward the
    /// lockout as a sign-in's does and the account-change audit skips what the check writes. A refusal writes its
    /// <see cref="AuthenticationActions.SignInFailed"/>, <see cref="AuthenticationActions.SecondFactorFailed"/>,
    /// <see cref="AuthenticationActions.LockedOut"/> or <see cref="AuthenticationActions.NotAllowed"/> row with
    /// <see cref="ReauthenticateStep"/>, in the session's sign-in agency's chain and with its <c>sid</c> (D21, #655). Writes no
    /// row for a success: the caller's <c>SessionUnlocked</c> or <c>Reauthenticated</c> row records it, before it takes effect.
    /// </summary>
    /// <param name="purpose">"Unlock" or "Re-authentication", for the rows' messages.</param>
    public async Task<SignInResult> CheckReauthenticationAsync(
        ApplicationUser user, SessionState session, string password, string? code, string purpose)
    {
        CredentialStep.Value = Reauthentication;
        using var turn = await TurnAsync(user);
        var wasLockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);

        // Identity's own check: refused for an account that may not sign in or is locked out, and a wrong password counts.
        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            await RecordReauthenticationRefusalAsync(session, result, wasLockedOut, purpose, "wrong password", secondStep: false);
            return result;
        }

        // A temporary password works for its lifetime only (roadmap 1.5, D14), for an unlock as for a sign-in: refused once
        // right, so the caller ends the session (its holder can do nothing more with it).
        if (TemporaryPasswords.HasExpired(user, clock.GetUtcNow().UtcDateTime))
        {
            await audit.RecordAsync(AuthenticationActions.NotAllowed, ReauthenticateStep, session,
                $"{purpose} refused: the temporary password has expired; an administrator must reset it.");
            return TemporaryPasswordExpired;
        }

        if (code is not null)
        {
            var authenticator = SecondFactorCodes.IsAuthenticatorCode(code);
            using var check = RecordsAuthenticatorTokenProvider.Watch();
            var accepted = authenticator
                ? await UserManager.VerifyTwoFactorTokenAsync(user, Options.Tokens.AuthenticatorTokenProvider, SecondFactorCodes.Authenticator(code))
                : (await UserManager.RedeemTwoFactorRecoveryCodeAsync(user, SecondFactorCodes.Recovery(code))).Succeeded;
            if (!accepted)
            {
                if (UserManager.SupportsUserLockout)
                    await UserManager.AccessFailedAsync(user);
                var lockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);
                var refused = lockedOut ? SignInResult.LockedOut : SignInResult.Failed;
                await RecordReauthenticationRefusalAsync(session, refused, wasLockedOut: false, purpose,
                    WhyRefused(check, authenticator ? "the authenticator code was wrong" : "the recovery code was wrong"), secondStep: true);
                return refused;
            }

            if (!authenticator)
                Logger.LogWarning("User {UserId} re-authenticated with a recovery code.", user.Id);
        }

        // Identity leaves the failed-attempt count of an account with a second factor for its second step to reset; this
        // check is the whole re-authentication.
        if (UserManager.SupportsUserLockout && await UserManager.GetAccessFailedCountAsync(user) > 0)
            await UserManager.ResetAccessFailedCountAsync(user);
        return SignInResult.Success;
    }

    /// <summary>
    /// Checks the current password of a user changing their own password in <paramref name="session"/> (roadmap 1.5, D15):
    /// in the credential scope (<see cref="IsSigningIn"/>), so a wrong one counts toward the lockout as a sign-in's does and
    /// the account-change audit skips what the check writes. A refusal writes its <see cref="AuthenticationActions.SignInFailed"/>,
    /// <see cref="AuthenticationActions.LockedOut"/> or <see cref="AuthenticationActions.NotAllowed"/> row with
    /// <see cref="SetPasswordStep"/>, in the session's sign-in agency's chain and with its <c>sid</c>. The change itself runs
    /// after this returns, outside the scope, so its <c>Account</c> rows are written.
    /// </summary>
    public async Task<SignInResult> CheckCurrentPasswordAsync(ApplicationUser user, SessionState session, string password)
    {
        CredentialStep.Value = PasswordChange;
        using var turn = await TurnAsync(user);
        var wasLockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);

        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            await RecordSessionRefusalAsync(session, result, wasLockedOut, "Password change", "wrong current password",
                secondStep: false, SetPasswordStep);
            return result;
        }

        // Identity leaves the failed-attempt count of an account with a second factor for its second step to reset; this
        // check is the whole proof.
        if (UserManager.SupportsUserLockout && await UserManager.GetAccessFailedCountAsync(user) > 0)
            await UserManager.ResetAccessFailedCountAsync(user);
        return SignInResult.Success;
    }

    /// <summary>
    /// Issues the cookie again in the current session after its user changed the password (roadmap 1.5, D15): the same
    /// <c>sid</c>, the new security stamp and no forced-change claim, the session's second factor kept, and now as the
    /// session's latest authentication (IA-11), recorded as <see cref="AuthenticationActions.SessionReissued"/>. Not
    /// <see cref="SignInManager{TUser}.RefreshSignInAsync"/>: that authenticates the old cookie first, whose security stamp the
    /// change has just replaced.
    /// </summary>
    /// <param name="otherSessionsEnded">How many of the account's other sessions the change ended, which the row states (a
    /// command that ends many has its own row with the count, "Interaction with 1.4's audit"); null when they could not be.</param>
    public async Task ReissueAfterPasswordChangeAsync(ApplicationUser user, int? otherSessionsEnded)
    {
        PasswordJustChanged.Value = true;
        OtherSessionsEnded.Value = otherSessionsEnded;
        var kept = Context.User.Claims
            .Where(c => c.Type is SignInSecurityOptions.AmrClaimType or ClaimTypes.AuthenticationMethod)
            .Select(c => new Claim(c.Type, c.Value))
            .ToList();
        await SignInWithClaimsAsync(user, new AuthenticationProperties { IsPersistent = false }, kept);
    }

    /// <summary>
    /// Gives back a recovery code a re-authentication spent when what it would restore could not be recorded, inside the
    /// credential scope as the check itself ran, so the account-change audit does not record it as the codes replaced.
    /// </summary>
    internal async Task GiveBackRecoveryCodeAsync(ApplicationUser user, string recoveryCode)
    {
        CredentialStep.Value = Reauthentication;
        await RestoreRecoveryCodeAsync(user, recoveryCode);
    }

    private Task RecordReauthenticationRefusalAsync(
        SessionState session, SignInResult result, bool wasLockedOut, string purpose, string wrong, bool secondStep) =>
        RecordSessionRefusalAsync(session, result, wasLockedOut, purpose, wrong, secondStep, ReauthenticateStep);

    private Task RecordSessionRefusalAsync(
        SessionState session, SignInResult result, bool wasLockedOut, string purpose, string wrong, bool secondStep, string step)
    {
        var (action, message) = result switch
        {
            { IsLockedOut: true } when wasLockedOut => (AuthenticationActions.LockedOut, $"{purpose} refused: the account is locked out."),
            { IsLockedOut: true } => (AuthenticationActions.LockedOut, $"{purpose} refused: {wrong}, and the account is now locked out."),
            { IsNotAllowed: true } => (AuthenticationActions.NotAllowed, $"{purpose} refused: the account may not sign in (deactivated)."),
            _ => (secondStep ? AuthenticationActions.SecondFactorFailed : AuthenticationActions.SignInFailed, $"{purpose} refused: {wrong}."),
        };
        return audit.RecordAsync(action, step, session, message);
    }

    /// <summary>
    /// The account whose first step this browser has done, or null when there is none, it is too long ago, or the account's
    /// password changed since (<see cref="PasswordRecheck.WasListedAsync"/>): a code must not finish a sign-in whose password is no
    /// longer the account's (roadmap 1.5, D15).
    /// </summary>
    public override async Task<ApplicationUser?> GetTwoFactorAuthenticationUserAsync()
    {
        var user = await base.GetTwoFactorAuthenticationUserAsync();
        return user is not null && await PasswordRecheck.WasListedAsync(Context, user) is null ? null : user;
    }

    /// <summary>
    /// Records a code refused because <see cref="GetTwoFactorAuthenticationUserAsync"/> gives nobody: of the account whose password
    /// step this browser did, when that no longer holds, so its trail shows somebody trying the old password; else of nobody.
    /// </summary>
    public async Task RecordNoFirstStepAsync(string step)
    {
        if (await base.GetTwoFactorAuthenticationUserAsync() is { } user)
            await audit.RecordAsync(AuthenticationActions.SecondFactorFailed, step, user, await PasswordRecheck.IsCarriedAsync(Context)
                ? FirstStepOutdated
                : "Sign-in refused: the password step was done before the server was updated, and has to be done again.");
        else
            await audit.RecordAnonymousAsync(AuthenticationActions.SecondFactorFailed, step,
                "Sign-in refused: the second step came without the first, or after it had expired.");
    }

    private const string FirstStepOutdated =
        "Sign-in refused: the account's password, sign-in or access changed after the password step, which has to be done again.";

    private async Task<SignInResult> SecondStepAsync(string step, string wrong, Func<Task<SignInResult>> signIn)
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        if (user is null)
        {
            await RecordNoFirstStepAsync(step);
            return SignInResult.Failed;
        }

        using var turn = await TurnAsync(user);
        // Once more, of the account as it is now that it is this sign-in's turn.
        if (await PasswordRecheck.WasListedAsync(Context, user) is not { } listed)
        {
            await audit.RecordAsync(AuthenticationActions.SecondFactorFailed, step, user, FirstStepOutdated);
            return SignInResult.Failed;
        }

        _listed = listed;
        var wasLockedOut = UserManager.SupportsUserLockout && await UserManager.IsLockedOutAsync(user);
        using var check = RecordsAuthenticatorTokenProvider.Watch();
        var result = await signIn();
        if (result.Succeeded)
            return await OutcomeAsync(result, user, AuthenticationActions.SecondFactorFailed, step);

        await RecordRefusalAsync(user, result, wasLockedOut, step, WhyRefused(check, wrong));
        return result;
    }

    /// <summary>
    /// What a refused second step's row says of the code (roadmap 1.5 PR 5a): a right code used before is told apart from a
    /// wrong one, since somebody else may have seen it. The person is told the same for both.
    /// </summary>
    private static string WhyRefused(RecordsAuthenticatorTokenProvider.CodeCheck check, string wrong) =>
        check.AlreadyUsed ? "the authenticator code, or a later one, had already been used"
        // Another request changed the account before this sign-in was done with it (a new authenticator, or a count of tries).
        : check.Right ? "the code was right, but the account changed while it was checked"
        : wrong;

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
