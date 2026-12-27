using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.UI.Services;
using Shared.Infrastructure.DemoVisits;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Demo;

public enum DemoEntryOutcome
{
    /// <summary>The visitor is signed in, in the role asked for.</summary>
    Entered,

    /// <summary>A change to the role the visitor has: nothing was done.</summary>
    AlreadyInRole,

    /// <summary>The demo is off, or, for a change of role, this server offers no choice or the caller is no demo visitor.</summary>
    NotOffered,

    /// <summary>The request named something that is not one of the roles offered here.</summary>
    UnknownRole,

    /// <summary>The demo account does not exist, may not sign in, or cannot stand for the role asked for.</summary>
    DemoAccountUnavailable,

    /// <summary>No account could be made for the role: the hour's limit is reached.</summary>
    Full,

    /// <summary>The visitor's account for the role is being made by another request, or may not be used any more.</summary>
    RoleUnavailable,
}

/// <param name="Account">The account signed in to, when the outcome is <see cref="DemoEntryOutcome.Entered"/>.</param>
/// <param name="Refusal">What the audit row of a refusal says; null when nothing was refused.</param>
/// <param name="About">The account that row is about, if one was found.</param>
public sealed record DemoEntryResult(
    DemoEntryOutcome Outcome, ApplicationUser? Account = null, string? Refusal = null, ApplicationUser? About = null);

/// <summary>
/// Signs visitors in to the public demo without a password, and changes their role later: the one place that does, for the sign-in
/// page's demo button and <c>PUT /api/v1/auth/demo-role</c>.
/// </summary>
/// <remarks>
/// It signs in only to the configured demo account and to accounts <see cref="DemoVisitorAccounts"/> made, and never to one a
/// request names: a request gives a <see cref="DemoVisitorRole.Key"/>, and a change of role looks only among the accounts of the
/// caller's own stay (<see cref="DemoVisit"/>), read from the caller's stored account.
/// </remarks>
public sealed class DemoEntry(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    DemoVisitorAccounts visitors,
    DemoRoleChoice choice,
    ISessionStore sessions,
    SignInAuditRecorder audit,
    DemoVisitLog visits,
    IConfiguration configuration,
    TimeProvider clock)
{
    /// <summary>The <c>EventType</c> of the rows a refused demo button writes.</summary>
    public const string SignInStep = "DemoSignIn";

    /// <summary>The <c>EventType</c> of the rows a refused change of role writes.</summary>
    public const string ChangeRoleStep = "DemoRoleChange";

    /// <summary>
    /// The cookie this project's own checks of the site send (<c>scripts/demo-browser/lib.js</c>), so that the list of the demo's visits
    /// sets them apart from people. Anybody may send it: all it does is that.
    /// </summary>
    public const string OwnCheckCookie = "ar-demo-check";

    /// <summary>
    /// The passwordless login target is configurable so an admin can point the demo button at any curated account
    /// (<c>Demo:LoginEmail</c>, the <c>Demo__LoginEmail</c> environment variable). It is intentionally separate from the
    /// <see cref="DemoSeeder"/>'s account so the seeder never repairs or stomps the chosen user's agency or roles. Falls back to the
    /// seeded demo account.
    /// </summary>
    private string DemoEmail => DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    /// <summary>
    /// Signs a new visitor in as <paramref name="roleKey"/>, or as a supervisor when it names none. The caller has checked the
    /// notice (<paramref name="noticeVersion"/>), which the session's row names.
    /// </summary>
    public async Task<DemoEntryResult> EnterAsync(string? roleKey, string noticeVersion, CancellationToken cancellationToken)
    {
        if (!DemoSignIn.IsOffered(configuration))
            return Refused(DemoEntryOutcome.NotOffered, "Sign-in refused: the demo is switched off on this server.");
        if (Offered(roleKey) is not { } role)
            return Refused(DemoEntryOutcome.UnknownRole, "Sign-in refused: the demo does not offer the role asked for.");

        var (demoUser, why) = await DemoAccountAsync(role);
        if (why is not null)
            return Refused(DemoEntryOutcome.DemoAccountUnavailable, $"Sign-in refused: {why}", demoUser);

        // Each visitor gets their own account copied from the demo account (agency, and its roles for a supervisor), so create
        // quotas, record locks and the audit trail are per visitor (issues #90, #92). A supervisor falls back to the shared account
        // when visitor accounts are disabled or the hourly cap is reached. The other roles never do: it would hand them another role.
        var account = visitors.Enabled
            ? await visitors.CreateVisitorAsync(demoUser!, role, DemoVisitorAccounts.NewVisit(), cancellationToken)
            : null;
        if (account is null && role != DemoVisitorRoles.Supervisor)
            return NoAccount("Sign-in refused");

        DemoEntryResult entered;
        using (AuditingSignInManager.AcknowledgingNotice(noticeVersion))
            entered = await SignInAsync(account ?? demoUser!, clock.GetUtcNow());
        var http = signInManager.Context;
        await visits.EnteredAsync(SessionIdOf(http), role.Name, UiAuditOrigin.AddressOf(http), IsOwnCheck(http));
        return entered;
    }

    /// <summary>
    /// Signs <paramref name="caller"/>, a demo visitor, in to their stay's account for <paramref name="roleKey"/>, made now if this is
    /// the first time they take that role. What they did in another role stays, under that account's name.
    /// </summary>
    public async Task<DemoEntryResult> ChangeRoleAsync(ClaimsPrincipal caller, string? roleKey, CancellationToken cancellationToken)
    {
        // Not the claims alone: the stay is read from the account, and the visit's start from the session, as they are stored now.
        var account = choice.CurrentOf(caller) is null ? null : await userManager.GetUserAsync(caller);
        var session = caller.FindFirstValue(AuditClaims.SessionId) is { } id ? await sessions.ReadAsync(id, cancellationToken) : null;
        if (account is null || session is null or { Ended: true } || !await MaySignInAsync(account))
            return Refused(DemoEntryOutcome.NotOffered, "Change of role refused: the account is not a demo visitor's, or this server offers no choice of role.");
        if (string.IsNullOrEmpty(roleKey) || Offered(roleKey) is not { } role)
            return Refused(DemoEntryOutcome.UnknownRole, "Change of role refused: the demo does not offer the role asked for.", account);

        // The shared demo account, which visitors past the hourly limit use, is nobody's stay: a change of role from it starts one.
        var stay = await visitors.IsVisitorAsync(account, cancellationToken) ? DemoVisit.Parse(account.UserName) : null;
        if ((stay?.Role ?? DemoVisitorRoles.Supervisor) == role)
            return new(DemoEntryOutcome.AlreadyInRole);

        // About the visitor who asked, not the demo account, which did nothing.
        var (demoUser, why) = await DemoAccountAsync(role);
        if (why is not null)
            return Refused(DemoEntryOutcome.DemoAccountUnavailable, $"Change of role refused: {why}", account);

        var visit = stay?.Visit ?? DemoVisitorAccounts.NewVisit();
        var (target, usable) = await visitors.FindVisitorAsync(role, visit, cancellationToken);
        if (target is null)
        {
            target = await visitors.CreateVisitorAsync(demoUser!, role, visit, cancellationToken);
            usable = target is not null;
            // None made: the limit, or another request of this stay made it first.
            if (target is null && (await visitors.FindVisitorAsync(role, visit, cancellationToken)).Account is null)
                return NoAccount("Change of role refused", account);
        }
        if (target is null || !usable || !await MaySignInAsync(target))
            return Refused(DemoEntryOutcome.RoleUnavailable, "Change of role refused: the visitor's account for that role is not ready or may not sign in.", account);

        // The stay ends when it would have ended: a change of role is no new visit.
        var since = DateTime.SpecifyKind(session.SignedInUtc, DateTimeKind.Utc);
        DemoEntryResult entered;
        using (AuditingSignInManager.ChangingDemoRole(since))
            entered = await SignInAsync(target, since);
        var http = signInManager.Context;
        await visits.RoleChangedAsync(session.Id, SessionIdOf(http), role.Name, since, UiAuditOrigin.AddressOf(http), IsOwnCheck(http));
        return entered;
    }

    /// <summary>
    /// Writes the audit row of a refusal (roadmap 1.4), about the account it found, or else <paramref name="caller"/>, who is signed in
    /// when it is a change of role. The caller of this method counts the try first, because each is a row.
    /// </summary>
    public async Task RecordRefusalAsync(DemoEntryResult result, string step, ClaimsPrincipal? caller = null)
    {
        if (result.Refusal is not { } message)
            return;
        if (result.About is { } account)
            await audit.RecordAsync(AuthenticationActions.NotAllowed, step, account, message);
        else if (caller?.Identity?.IsAuthenticated == true)
            await audit.RecordAsync(AuthenticationActions.NotAllowed, step, caller, message);
        else
            await audit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, step, message);
    }

    /// <summary>
    /// The role <paramref name="key"/> names among those offered. Where there is no choice, the demo button's own is the only one,
    /// whether the request names it or not.
    /// </summary>
    private DemoVisitorRole? Offered(string? key) =>
        DemoVisitorRoles.Find(key) is { } role && (choice.IsOffered || role == DemoVisitorRoles.Default) ? role : null;

    /// <summary>
    /// The account the demo button signs in to, or why nobody gets in by it now, and then the account if there is one. A role other than
    /// its own needs it to be the supervisor it is seeded as: an administrator who gave it less meant visitors to have less.
    /// </summary>
    private async Task<(ApplicationUser? Account, string? WhyNot)> DemoAccountAsync(DemoVisitorRole role)
    {
        var account = await userManager.FindByEmailAsync(DemoEmail);
        if (account is null)
            return (null, "the demo account does not exist.");
        if (!await signInManager.CanSignInAsync(account))
            return (account, "the demo account may not sign in (deactivated).");
        if (role.ProductRole is not null && !await visitors.IsSupervisorAsync(account))
            return (account, "the demo account is not a supervisor, so no other role is offered.");
        return (account, null);
    }

    /// <summary>
    /// <c>SignInAsync</c> skips the checks a sign-in with a password makes, so they are made here: a deactivated or locked account must
    /// not be usable either.
    /// </summary>
    private async Task<bool> MaySignInAsync(ApplicationUser account) =>
        await signInManager.CanSignInAsync(account) && !await userManager.IsLockedOutAsync(account);

    private async Task<DemoEntryResult> SignInAsync(ApplicationUser account, DateTimeOffset since)
    {
        // An absolute 12-hour ticket from the visitor's arrival, so demo sessions don't accumulate indefinitely.
        var properties = new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = since.Add(DemoUserDefaults.SessionLifetime),
            AllowRefresh = false,
        };
        // Named, so the audit records a new demo session even for a browser already signed in to the shared account.
        await signInManager.SignInAsync(account, properties, AuditingSignInManager.DemoAuthenticationMethod);
        return new(DemoEntryOutcome.Entered, account);
    }

    /// <summary>The session just issued: Identity makes its principal the request's user once it has signed it in.</summary>
    private static string? SessionIdOf(HttpContext http) => http.User.FindFirstValue(AuditClaims.SessionId);

    private static bool IsOwnCheck(HttpContext http) => http.Request.Cookies.ContainsKey(OwnCheckCookie);

    private static DemoEntryResult NoAccount(string refused, ApplicationUser? about = null) =>
        Refused(DemoEntryOutcome.Full, $"{refused}: no visitor account could be made (the hour's limit is reached, or it failed).", about);

    private static DemoEntryResult Refused(DemoEntryOutcome outcome, string message, ApplicationUser? about = null) =>
        new(outcome, Refusal: message, About: about);
}
