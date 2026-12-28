using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Unlocking a session locked for inactivity (roadmap 1.5 PR 3a, D5, D16; CJIS AC-11, IA-5 j (11)): the password, and from
/// 30 minutes of inactivity an authenticator or recovery code too, or "Continue" for a demo visitor. A locked session's page
/// loads come here (<c>SessionStateMiddleware</c>), and it returns to the page asked for (<c>returnUrl</c>, local only).
/// Opened in a session that is not locked it asks for the password and makes now the session's latest authentication: the
/// one place a classic page sends a user to re-authenticate (D19, PR 7b). "Sign in as someone else" signs out first.
/// </summary>
/// <remarks>
/// The rule is <see cref="SessionReauthenticator"/>'s, which <c>POST /api/v1/auth/reauthenticate</c> follows too. The session
/// keeps its <c>sid</c>, so no cookie is issued. The antiforgery token is checked here, as on the sign-out page, so a POST
/// from a session that ended while the page was open goes to the sign-in page rather than an error.
/// </remarks>
[IgnoreAntiforgeryToken]
public class UnlockModel(
    SessionReauthenticator sessions,
    SignInManager<ApplicationUser> signInManager,
    IAntiforgery antiforgery,
    SignInThrottle throttle,
    ILogger<UnlockModel> logger) : PageModel
{
    public const string PagePath = "/account/unlock";

    /// <summary>The fields' model-state keys, as <c>asp-validation-for="Input.…"</c> looks them up.</summary>
    private const string PasswordField = nameof(Input) + "." + nameof(InputModel.Password);
    private const string CodeField = nameof(Input) + "." + nameof(InputModel.Code);

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string ReturnUrl { get; private set; } = "/";

    /// <summary>The session is locked (else this is a re-authentication in an open session).</summary>
    public bool Locked { get; private set; }

    public bool NeedsCode { get; private set; }

    public bool Demo { get; private set; }

    public bool CanUnlock { get; private set; } = true;

    public string? SignedInAs { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        if (User.Identity?.IsAuthenticated != true)
            return SignIn();
        return await ShowAsync() ? Page() : SignIn();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        if (User.Identity?.IsAuthenticated != true)
            return SignIn();
        // A token from another page or session shows the page again, with a token for the session the browser holds now.
        if (!await antiforgery.IsRequestValidAsync(HttpContext))
            return RedirectToPage(new { returnUrl = ReturnUrl });

        // As the API refuses it (400 validation): a code longer than any real one is not checked.
        if (Input.Code is { Length: > SecondFactorCodes.MaxLength })
        {
            ModelState.AddModelError(CodeField, "That code is too long.");
            Input = new InputModel();
            return await ShowAsync() ? Page() : SignIn();
        }

        // Before anything is checked, counted apart from sign-in, so a flood there never keeps a session locked (1.5 PR 7a, D17).
        using var attempt = throttle.Begin(HttpContext, SignInTryKind.Reauthentication, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (attempt.IsRefused)
        {
            this.Refuse(attempt);
            Input = new InputModel();
            return await ShowAsync() ? Page() : SignIn();
        }

        // A code may be used up whatever follows, so the box is empty for the next one: a field shows what was posted while
        // ModelState holds it.
        ModelState.Remove(CodeField);
        ReauthenticationOutcome outcome;
        try
        {
            outcome = await attempt.WatchAsync(sessions.ReauthenticateAsync(User, Input.Password, Input.Code, CancellationToken.None));
        }
        catch (AuditUnavailableException)
        {
            ModelState.AddModelError(string.Empty, "Your unlock could not be recorded, so it did not take effect. Try again in a moment"
                + (SecondFactorCodes.IsAuthenticatorCode(Input.Code ?? string.Empty) ? ", with the next code your app shows." : "."));
            Input = new InputModel();
            return await ShowAsync() ? Page() : SignIn();
        }

        attempt.GiveBackUnlessWrong(outcome);
        switch (outcome)
        {
            case ReauthenticationOutcome.Unlocked:
            case ReauthenticationOutcome.Reauthenticated:
                return LocalRedirect(ReturnUrl);
            case ReauthenticationOutcome.SessionEnded:
                TempData["LoginError"] = "Your session has ended. Sign in again.";
                return SignIn();
            case ReauthenticationOutcome.PasswordMissing:
                ModelState.AddModelError(PasswordField, "Enter your password.");
                break;
            case ReauthenticationOutcome.CodeRequired:
                ModelState.AddModelError(CodeField, "Enter the code from your authenticator app, or a recovery code.");
                break;
            case ReauthenticationOutcome.Refused:
                ModelState.AddModelError(string.Empty, SecondFactorCodes.ReauthenticationRefused(Input.Code));
                break;
            case ReauthenticationOutcome.CannotUnlock:
                logger.LogInformation("A session that could not be unlocked was shown the way to sign in again.");
                break;
        }

        Input = new InputModel();
        return await ShowAsync() ? Page() : SignIn();
    }

    /// <summary>"Sign in as someone else": signs the session out (its row and its <c>SignOut</c> row), then the sign-in page.</summary>
    public async Task<IActionResult> OnPostSignOutAsync()
    {
        if (User.Identity?.IsAuthenticated != true)
            return SignIn();
        if (!await antiforgery.IsRequestValidAsync(HttpContext))
            return RedirectToPage();

        await signInManager.SignOutAsync();
        return LocalRedirect("~/account/login");
    }

    /// <summary>Reads the session for the form; false when it is no longer open.</summary>
    private async Task<bool> ShowAsync()
    {
        if (await sessions.StatusAsync(User, CancellationToken.None) is not { } status)
            return false;

        Locked = status.Locked;
        NeedsCode = status.UnlockNeedsCode;
        Demo = status.Demo;
        CanUnlock = status.CanUnlock;
        SignedInAs = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        return true;
    }

    private IActionResult SignIn() => RedirectToPage("./Login", new { returnUrl = ReturnUrl });

    /// <summary>A local address to return to, never this page or the sign-out page; the start page otherwise.</summary>
    private string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
        && !returnUrl.StartsWith(PagePath, StringComparison.OrdinalIgnoreCase)
        && !returnUrl.StartsWith("/account/logout", StringComparison.OrdinalIgnoreCase)
            ? returnUrl
            : "/";

    public class InputModel
    {
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string? Password { get; set; }

        [StringLength(SecondFactorCodes.MaxLength)]
        [Display(Name = "Code")]
        public string? Code { get; set; }
    }
}
