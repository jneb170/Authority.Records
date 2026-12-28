using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Setting a new password (roadmap 1.5, D14 and D15; CJIS IA-5 e, IA-5(1)(a)(2) and (4), IA-11): the page a session whose
/// account must set one is confined to (<see cref="Middleware.MustChangePasswordMiddleware"/>: a temporary password from an
/// administrator, a reset second factor, or a password that is on the banned list or too old), and the page every user changes
/// their own password on, in place of the Blazor page that could not issue the cookie again. The rule is <see cref="OwnPasswordChange"/>'s.
/// </summary>
/// <remarks>
/// A plain Razor Page, as sign-in, enrolment and unlock are, because the cookie is issued again here: the same <c>sid</c>,
/// the new security stamp, now as the session's latest authentication, and the account's other sessions ended. The rules
/// that apply (the minimum of the account's primary agency, and the words a password may not hold) are shown beside the
/// new password's field as the user types (IA-5(1)(a)(4)); a refusal gives each rule's reason. A forced change returns to
/// the page asked for (<c>returnUrl</c>, local only), through enrolment when the account must still enrol.
/// </remarks>
[Authorize]
public class SetPasswordModel(
    OwnPasswordChange passwords,
    SignInManager<ApplicationUser> signInManager,
    IAccountRules rules,
    SignInThrottle throttle,
    TimeProvider time,
    ILogger<SetPasswordModel> logger) : PageModel
{
    public const string PagePath = "/account/set-password";

    /// <summary>The Blazor page this one replaced (D15): its address answers with a redirect here, for bookmarks and the header's link.</summary>
    public const string OldPagePath = "/account/change-password";

    private const string CurrentField = nameof(Input) + "." + nameof(InputModel.CurrentPassword);
    private const string NewField = nameof(Input) + "." + nameof(InputModel.NewPassword);

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string ReturnUrl { get; private set; } = "/";

    /// <summary>Why the account must set a new password (<see cref="PasswordChangeReasons"/>), or null for a change by choice.</summary>
    public string? Reason { get; private set; }

    public DateTime? TemporaryExpiresUtc { get; private set; }

    public int MinimumLength { get; private set; } = ConfigurationKeys.DefaultPasswordMinimumLength;

    /// <summary>How many days a password may be used, for an account whose password is too old.</summary>
    public int MaxAgeDays { get; private set; } = ConfigurationKeys.DefaultPasswordMaxAgeDays;

    public bool IsDemoAccount { get; private set; }

    /// <summary>A change by choice succeeded: the page says so and offers the way back.</summary>
    public bool Changed { get; private set; }

    /// <summary>The temporary password has expired: only an administrator's reset helps.</summary>
    public bool Expired { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        return await LoadAsync() ? Page() : SignIn();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        if (!await LoadAsync())
            return SignIn();

        // A demo account goes straight to the rule, which refuses it and records the refusal.
        if (!IsDemoAccount && string.IsNullOrEmpty(Input.CurrentPassword))
            ModelState.AddModelError(CurrentField, Reason == PasswordChangeReasons.Temporary
                ? "Enter the temporary password your administrator gave you."
                : "Enter your current password.");
        if (!IsDemoAccount && string.IsNullOrEmpty(Input.NewPassword))
            ModelState.AddModelError(NewField, "Enter a new password.");
        else if (!IsDemoAccount && !string.Equals(Input.NewPassword, Input.ConfirmPassword, StringComparison.Ordinal))
            ModelState.AddModelError(nameof(Input) + "." + nameof(InputModel.ConfirmPassword), "The two new passwords are not the same.");
        if (!ModelState.IsValid)
            return Cleared();

        // Before the current password is checked, counted as an unlock is (roadmap 1.5 PR 7a, D17).
        using var attempt = throttle.Begin(HttpContext, SignInTryKind.Reauthentication, User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (attempt.IsRefused)
        {
            this.Refuse(attempt);
            return Cleared();
        }

        OwnPasswordChangeResult result;
        try
        {
            result = await attempt.WatchAsync(passwords.ChangeAsync(User, Input.CurrentPassword ?? string.Empty,
                Input.NewPassword ?? string.Empty, HttpContext.RequestAborted));
        }
        catch (AuditUnavailableException)
        {
            // The password changed; the row that would issue this session's cookie again could not be written, so it was not
            // issued and the old one stops at its next check. Signing in again with the new password is the way on.
            logger.LogWarning("A password was changed but its session could not be issued again; the user signs in again.");
            // The server ends the session (its row, and its end row where the trail takes one), not the user.
            using (AuditingSignInManager.EndingSession("its password was changed, and the session could not be issued again"))
                await signInManager.SignOutAsync();
            TempData["LoginError"] = "Your password was changed, but your session could not be renewed. Sign in with your new password.";
            return SignIn();
        }

        // The current password was right. A new one the rules refuse is not a wrong try, however many are turned down.
        if (result.Outcome is OwnPasswordChangeOutcome.Changed or OwnPasswordChangeOutcome.SamePassword or OwnPasswordChangeOutcome.Refused)
            attempt.GiveBack();

        switch (result.Outcome)
        {
            case OwnPasswordChangeOutcome.Changed when Reason is not null:
                return LocalRedirect(ReturnUrl);
            case OwnPasswordChangeOutcome.Changed:
                Changed = true;
                Reason = null;
                return Cleared();
            case OwnPasswordChangeOutcome.SessionEnded:
                TempData["LoginError"] = "Your session has ended. Sign in again.";
                return SignIn();
            case OwnPasswordChangeOutcome.LockedOut:
            case OwnPasswordChangeOutcome.NotAllowed:
                // The session has ended with its row; the cookie goes without a sign-out row of its own.
                await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                TempData["LoginError"] = LoginModel.FailedSignInMessage;
                return SignIn();
            case OwnPasswordChangeOutcome.DemoAccount:
                IsDemoAccount = true;
                return Cleared();
            case OwnPasswordChangeOutcome.WrongPassword:
                ModelState.AddModelError(CurrentField, Reason == PasswordChangeReasons.Temporary
                    ? "That is not the temporary password. After repeated wrong attempts the account is locked."
                    : "That is not your current password. After repeated wrong attempts the account is locked.");
                return Cleared();
            case OwnPasswordChangeOutcome.TemporaryExpired:
                Expired = true;
                return Cleared();
            case OwnPasswordChangeOutcome.SamePassword:
                ModelState.AddModelError(NewField, "Choose a new password, not the one you have now.");
                return Cleared();
            default:
                foreach (var error in result.Errors)
                    ModelState.AddModelError(NewField, error.Description);
                return Cleared();
        }
    }

    /// <summary>The page again, with no password left in its fields.</summary>
    private PageResult Cleared()
    {
        Input = new InputModel();
        return Page();
    }

    /// <summary>Reads the account for the page; false when the session is no longer open.</summary>
    private async Task<bool> LoadAsync()
    {
        if (await passwords.AccountAsync(User, HttpContext.RequestAborted) is not { } user)
            return false;

        IsDemoAccount = await passwords.IsDemoAccountAsync(user);
        Reason = user.PasswordChangeRequired;
        TemporaryExpiresUtc = Reason == PasswordChangeReasons.Temporary ? user.TemporaryPasswordExpiresUtc : null;
        Expired = TemporaryPasswords.HasExpired(user, time.GetUtcNow().UtcDateTime);
        MinimumLength = await rules.PasswordMinimumLengthAsync(user.AgencyId, HttpContext.RequestAborted);
        if (Reason == PasswordChangeReasons.Expired)
            MaxAgeDays = await rules.PasswordMaxAgeDaysAsync(user.AgencyId, HttpContext.RequestAborted);
        return true;
    }

    private RedirectToPageResult SignIn() => RedirectToPage("./Login", new { returnUrl = ReturnUrl });

    /// <summary>A local address to return to, never this page, its old address or the sign-out page; the start page otherwise.</summary>
    private string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
        && !returnUrl.StartsWith(PagePath, StringComparison.OrdinalIgnoreCase)
        && !returnUrl.StartsWith(OldPagePath, StringComparison.OrdinalIgnoreCase)
        && !returnUrl.StartsWith("/account/logout", StringComparison.OrdinalIgnoreCase)
            ? returnUrl
            : "/";

    public class InputModel
    {
        [DataType(DataType.Password)]
        [Display(Name = "Current password")]
        public string? CurrentPassword { get; set; }

        [DataType(DataType.Password)]
        [Display(Name = "New password")]
        public string? NewPassword { get; set; }

        [DataType(DataType.Password)]
        [Display(Name = "New password again")]
        public string? ConfirmPassword { get; set; }
    }
}
