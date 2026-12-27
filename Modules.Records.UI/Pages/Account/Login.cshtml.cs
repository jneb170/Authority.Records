using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;
using System.ComponentModel.DataAnnotations;

namespace Modules.Records.UI.Pages.Account;

[AllowAnonymous]
public class LoginModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IConfiguration _configuration;
    private readonly DemoVisitorAccounts _visitorAccounts;
    private readonly SignInAuditRecorder _signInAudit;
    private readonly SignInSecurityOptions _security;
    private readonly SignInThrottle _throttle;

    public LoginModel(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IConfiguration configuration,
        DemoVisitorAccounts visitorAccounts,
        SignInAuditRecorder signInAudit,
        IOptions<SignInSecurityOptions> security,
        SignInThrottle throttle)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _configuration = configuration;
        _visitorAccounts = visitorAccounts;
        _signInAudit = signInAudit;
        _security = security.Value;
        _throttle = throttle;
    }

    /// <summary>Shown for every failed sign-in: wrong credentials, a deactivated account or a locked one.</summary>
    public const string FailedSignInMessage =
        "Invalid email or password, or the account is locked. After repeated failed attempts an account " +
        "stays locked until an administrator unlocks it.";

    /// <summary>
    /// Shown after a right code when the account's password, sign-in or access changed since the password step (roadmap 1.5 PR 6b):
    /// the account may have another password now.
    /// </summary>
    public const string AccountChangedMessage =
        "Your account changed while you were signing in. Sign in again with your current password.";

    /// <summary>
    /// A temporary password whose 7 days have passed (roadmap 1.5, D14). Shown only once the password was right, so it tells
    /// a guesser nothing a wrong password would not.
    /// </summary>
    public const string TemporaryPasswordExpiredMessage =
        "This temporary password has expired. Ask your administrator to reset your password.";

    /// <summary>
    /// Shown when a form came without the notice's tick, or from a page that showed another notice or none (one left open since
    /// before the notice changed). The page comes back with the present notice, and selecting the button again signs in.
    /// </summary>
    public const string NoticeNotTickedMessage = "Tick the box to acknowledge the notice, then sign in.";

    /// <inheritdoc cref="NoticeNotTickedMessage"/>
    public const string NoticeNotShownMessage =
        "The notice about using this system has changed since this page was opened. Read it, then sign in.";

    [BindProperty]
    public InputModel Input { get; set; } = default!;

    /// <summary>
    /// The notice the submitted form showed (<see cref="LogonNotice.Version"/>), from its hidden field. From the form alone, as
    /// <see cref="NoticeAcknowledged"/> is: an unticked box sends nothing, and a link's query must not answer for it.
    /// </summary>
    [BindProperty, FromForm]
    public string? NoticeVersion { get; set; }

    /// <summary>Whether the submitted form's box was ticked, where the notice asks for a tick.</summary>
    [BindProperty, FromForm]
    public bool NoticeAcknowledged { get; set; }

    /// <summary>The notice shown before every field and every sign-in button (roadmap 1.5 PR 4, D10; CJIS AC-8).</summary>
    public LogonNotice Notice { get; private set; } = default!;

    /// <summary>
    /// The <c>returnUrl</c> the page was asked with, if any: the page a signed-out visitor followed a link to. Every
    /// form carries it in its action.
    /// </summary>
    public string? ReturnUrl { get; set; }

    /// <summary>Whether the page answers a demo button that was refused, so its message belongs to that button.</summary>
    public bool DemoRefused { get; private set; }

    /// <summary>Project panel shown beside the sign-in card (demo deployments).</summary>
    public AboutPanel About { get; private set; } = AboutPanel.Disabled;

    /// <summary>Whether the server offers the demo, and so has the public page about it (<c>/app/about</c>).</summary>
    public bool DemoOffered { get; private set; }

    /// <summary>
    /// Whether the page answers a refused sign-in with a password: the card is below the project panel, so the page then opens
    /// on its email field, beside the reason.
    /// </summary>
    public bool SignInRefused { get; private set; }

    /// <summary>Whether the form came without the notice, so its message belongs above the notice, which is to be read first.</summary>
    public bool NoticeRefused { get; private set; }

    public override void OnPageHandlerExecuting(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutingContext context)
    {
        About = AboutPanel.FromConfiguration(_configuration);
        Notice = Demo.DemoSignIn.Notice(_security, _configuration);
        DemoOffered = Demo.DemoSignIn.IsOffered(_configuration);
        base.OnPageHandlerExecuting(context);
    }

    public void OnGet(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;

        // Set by LoginMfa when second-factor failures lock the account or it changed since the password step.
        if (TempData["LoginError"] is string error)
        {
            SignInRefused = true;
            ModelState.AddModelError(string.Empty, error);
        }
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;
        SignInRefused = true; // The page is shown again only when the sign-in is refused; otherwise the user is redirected.
        returnUrl ??= Url.Content("~/");

        // Before anything is read or recorded: past the limit of wrong tries from here, nothing is (roadmap 1.5 PR 7a, D17).
        using var attempt = _throttle.Begin(HttpContext, SignInTryKind.SignIn, Input?.Email);
        if (attempt.IsRefused)
            return Refused(attempt);

        // The notice first: nothing typed is checked for a form that did not acknowledge it.
        if (!Notice.IsAcknowledgedBy(NoticeVersion, NoticeAcknowledged))
            return await NoticeNotAcknowledgedAsync("SignInPage", Input?.Email);

        if (!ModelState.IsValid)
        {
            // An attempt all the same (roadmap 1.4); what was typed is kept only as the recorder keeps it.
            await _signInAudit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "SignInPage",
                "Sign-in refused: the form was incomplete or not valid.", attemptedName: Input?.Email);
            return Page();
        }

        // lockoutOnFailure: consecutive failures lock the account (CJIS AC-7, limit and duration in
        // SignInSecurityOptions). A locked account is refused even with the right password.
        Microsoft.AspNetCore.Identity.SignInResult result;
        using (AuditingSignInManager.AcknowledgingNotice(Notice.Version))
        {
            result = await attempt.WatchAsync(_signInManager.PasswordSignInAsync(
                Input!.Email, Input.Password, isPersistent: false, lockoutOnFailure: true));
        }

        // The password was right, so the try does not count toward the limit; a code step has a try of its own.
        if (result.Succeeded || result.RequiresTwoFactor)
            attempt.GiveBack();

        if (result.Succeeded)
            return LocalRedirect(returnUrl);

        // Password accepted; the second factor comes next. SignInManager has set the short-lived
        // two-factor cookie that LoginMfa reads, and no application cookie yet.
        if (result.RequiresTwoFactor)
            return RedirectToPage("./LoginMfa", new { returnUrl });

        if (ReferenceEquals(result, AuditingSignInManager.TemporaryPasswordExpired))
        {
            ModelState.AddModelError(string.Empty, TemporaryPasswordExpiredMessage);
            return Page();
        }

        // Deactivated accounts come back as NotAllowed (see ActiveUserConfirmation) and locked ones
        // as IsLockedOut. Identity returns both before checking the password, so all failures get
        // one message rather than revealing which accounts exist, are deactivated or are locked.
        ModelState.AddModelError(string.Empty, FailedSignInMessage);
        return Page();
    }

    /// <summary>The page again, saying how long to wait, with no password checked (roadmap 1.5 PR 7a).</summary>
    private PageResult Refused(SignInTry attempt)
    {
        this.Refuse(attempt);
        return Page();
    }

    /// <summary>
    /// Refuses a form that did not acknowledge the notice, recorded as a refused attempt, and shows the page again with the
    /// notice (roadmap 1.5 PR 4). What was typed is kept only as the recorder keeps it.
    /// </summary>
    private async Task<IActionResult> NoticeNotAcknowledgedAsync(string step, string? attemptedName)
    {
        await _signInAudit.RecordAnonymousAsync(AuthenticationActions.NoticeNotAcknowledged, step,
            "Sign-in refused: the notice shown before signing in was not acknowledged.", attemptedName);
        NoticeRefused = true;
        SignInRefused = false;
        ModelState.AddModelError(string.Empty, Notice.IsVersion(NoticeVersion) ? NoticeNotTickedMessage : NoticeNotShownMessage);
        return Page();
    }

    public async Task<IActionResult> OnPostDemoAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;
        DemoRefused = true; // The page is shown again only when the button is refused; otherwise the visitor is redirected.

        // The button has no limit but the visitor accounts' own (D17). A press refused below counts as a wrong try, because each is
        // a row in the audit trail: with the demo switched off, nothing else would bound them.
        SignInTry CountRefusal()
        {
            using var press = _throttle.Begin(HttpContext, SignInTryKind.SignIn, account: null);
            return press;
        }

        // A server with the demo switched off signs no one in without a password, whoever posts here.
        if (!Demo.DemoSignIn.IsOffered(_configuration))
        {
            if (CountRefusal() is { IsRefused: true } tooMany)
                return Refused(tooMany);
            await _signInAudit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "DemoSignIn",
                "Sign-in refused: the demo is switched off on this server.");
            ModelState.AddModelError(string.Empty, "Demo account is not available.");
            return Page();
        }

        if (!Notice.IsAcknowledgedBy(NoticeVersion, NoticeAcknowledged))
        {
            if (CountRefusal() is { IsRefused: true } tooMany)
                return Refused(tooMany);
            // The demo's form has no email or password: their "required" messages are not about it.
            ModelState.Clear();
            return await NoticeNotAcknowledgedAsync("DemoSignIn", attemptedName: null);
        }

        // The passwordless login target is configurable so an admin can point
        // "Try the demo" at any curated account (set "Demo:LoginEmail" in app
        // config / the Demo__LoginEmail environment variable). It is intentionally separate from the
        // DemoSeeder's account so the seeder never repairs/stomps the chosen
        // user's agency or roles. Falls back to the seeded demo account.
        var demoEmail = _configuration["Demo:LoginEmail"];
        if (string.IsNullOrWhiteSpace(demoEmail))
            demoEmail = DemoUserDefaults.Email;

        var demoUser = await _userManager.FindByEmailAsync(demoEmail);
        // SignInAsync skips the pre-sign-in checks PasswordSignInAsync performs, so apply
        // them here: a deactivated demo account must not be usable either.
        if (demoUser is null || !await _signInManager.CanSignInAsync(demoUser))
        {
            if (CountRefusal() is { IsRefused: true } tooMany)
                return Refused(tooMany);
            await (demoUser is null
                ? _signInAudit.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "DemoSignIn",
                    "Sign-in refused: the demo account does not exist.")
                : _signInAudit.RecordAsync(AuthenticationActions.NotAllowed, "DemoSignIn", demoUser,
                    "Sign-in refused: the demo account may not sign in (deactivated)."));
            ModelState.AddModelError(string.Empty, "Demo account is not available.");
            return Page();
        }

        // Bypass the password challenge — the credentials live server-side and
        // are not surfaced to the client. Use an absolute 12h ticket so demo
        // sessions don't accumulate indefinitely.
        var properties = new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = DateTimeOffset.UtcNow.Add(DemoUserDefaults.SessionLifetime),
            AllowRefresh = false,
        };

        // Each visitor gets their own account copied from the demo account (agency, roles), so create
        // quotas, record locks and the audit trail are per visitor (issues #90, #92). Falls back to the
        // shared account when visitor accounts are disabled or the hourly cap is reached.
        var signInAs = demoUser;
        if (_visitorAccounts.Enabled)
            signInAs = await _visitorAccounts.CreateVisitorAsync(demoUser, HttpContext.RequestAborted) ?? demoUser;

        // Named, so the audit records a new demo session even for a browser already signed in to the shared account.
        using (AuditingSignInManager.AcknowledgingNotice(Notice.Version))
            await _signInManager.SignInAsync(signInAs, properties, AuditingSignInManager.DemoAuthenticationMethod);
        return LocalRedirect(DemoLandingUrl(returnUrl, Url));
    }

    /// <summary>
    /// Where a demo sign-in lands: the page the visitor followed a link to, a classic page or one in the React app,
    /// or else the React app's start (<c>/app/start</c>), which is their starting screen. The site's root is not a page asked for (it only redirects,
    /// <see cref="ClassicRedirects"/>): a signed-out visit to the bare address is sent here with <c>ReturnUrl=/</c>. Only
    /// a local URL in printable ASCII is followed, so a crafted link cannot send a visitor to another site, nor make
    /// the redirect fail after the visitor's account was made (the server refuses any other character in a
    /// <c>Location</c> header; a link the app or the sign-in challenge makes is percent-encoded). Anything else lands on
    /// the app's start. A sign-in with a password keeps its own landing (OnPostAsync).
    /// </summary>
    internal static string DemoLandingUrl(string? returnUrl, IUrlHelper url)
    {
        var siteRoot = url.Content("~/");
        // The root with only a query or fragment (a shared link such as /?utm_source=x) names no page either.
        var path = returnUrl?.Split('?', '#')[0];
        var asked = !string.IsNullOrEmpty(path) && path != "/" && path != "~/" && path != siteRoot;
        var followable = asked && returnUrl!.All(c => c is >= ' ' and <= '~') && url.IsLocalUrl(returnUrl);
        return followable ? returnUrl! : url.Content("~" + WebAppEndpoints.StartPath);
    }

    /// <summary>
    /// Settings for the "About this project" panel, bound from the <c>About</c>
    /// configuration section (env vars <c>About__AuthorName</c>, <c>About__LinkedInUrl</c>, <c>About__WebsiteUrl</c>;
    /// <c>About__Enabled=false</c> hides it). The React app's page about the demo shows the same names and links
    /// (<c>GET /api/v1/auth/options</c>).
    /// </summary>
    public sealed record AboutPanel(bool Enabled, string? AuthorName, string? LinkedInUrl, string? WebsiteUrl)
    {
        public static readonly AboutPanel Disabled = new(false, null, null, null);

        /// <summary>Whether there is anybody or anything to name: with nothing configured, no empty line is shown.</summary>
        public bool NamesAnyone => AuthorName is not null || LinkedInUrl is not null || WebsiteUrl is not null;

        public static AboutPanel FromConfiguration(IConfiguration configuration)
        {
            var section = configuration.GetSection("About");
            return new AboutPanel(
                Enabled: section.GetValue("Enabled", true),
                AuthorName: Clean(section["AuthorName"]),
                LinkedInUrl: SafeUrl(section["LinkedInUrl"]),
                WebsiteUrl: SafeUrl(section["WebsiteUrl"]));
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        // Only absolute http(s) links are rendered; anything else is ignored.
        private static string? SafeUrl(string? value)
            => Uri.TryCreate(Clean(value), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                ? uri.ToString()
                : null;
    }

    public class InputModel
    {
        [Required, EmailAddress]
        public string Email { get; set; } = string.Empty;

        [Required, DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }
}
