using Modules.Records.Application.Abstractions.Audit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;
using System.ComponentModel.DataAnnotations;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Second sign-in step for accounts with an authenticator app enrolled: the password was accepted
/// by <see cref="LoginModel"/>, which left Identity's short-lived two-factor cookie. A code from the
/// app or a one-time recovery code completes the sign-in. Failed codes count toward lockout.
/// </summary>
[AllowAnonymous]
public class LoginMfaModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly ILogger<LoginMfaModel> _logger;

    private readonly SignInAuditRecorder _signInAudit;
    private readonly SignInThrottle _throttle;

    public LoginMfaModel(
        SignInManager<ApplicationUser> signInManager, ILogger<LoginMfaModel> logger, SignInAuditRecorder signInAudit, SignInThrottle throttle)
    {
        _throttle = throttle;
        _signInAudit = signInAudit;
        _signInManager = signInManager;
        _logger = logger;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>True when the form asks for a recovery code instead of an authenticator code.</summary>
    [BindProperty(SupportsGet = true)]
    public bool UseRecoveryCode { get; set; }

    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl = null)
    {
        // The two-factor cookie lasts a few minutes; without it the password step must be repeated.
        if (await _signInManager.GetTwoFactorAuthenticationUserAsync() is null)
            return RedirectToPage("./Login", new { returnUrl });

        ReturnUrl = returnUrl ?? Url.Content("~/");
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl ?? Url.Content("~/");

        var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();

        // Before the code is looked at, under the name the password step was counted under (roadmap 1.5 PR 7a, D17).
        using var attempt = _throttle.Begin(HttpContext, SignInTryKind.SignIn, user?.UserName);
        if (attempt.IsRefused)
        {
            this.Refuse(attempt);
            return Page();
        }

        // Refusals decided here are attempts all the same (roadmap 1.4): the sign-in manager never sees them.
        if (user is null)
        {
            await ((AuditingSignInManager)_signInManager).RecordNoFirstStepAsync("SecondFactorPage");
            return RedirectToPage("./Login", new { returnUrl = ReturnUrl });
        }

        if (!ModelState.IsValid)
        {
            await _signInAudit.RecordAsync(AuthenticationActions.SecondFactorFailed, "SecondFactorPage", user,
                "Sign-in refused: the code was blank or not valid.");
            return Page();
        }

        var result = await attempt.WatchAsync(UseRecoveryCode
            ? _signInManager.TwoFactorRecoveryCodeSignInAsync(NormalizeRecoveryCode(Input.Code))
            : _signInManager.TwoFactorAuthenticatorSignInAsync(
                NormalizeAuthenticatorCode(Input.Code), isPersistent: false, rememberClient: false));

        if (result.Succeeded)
        {
            attempt.GiveBack();
            if (UseRecoveryCode)
                _logger.LogWarning("User {UserId} signed in with a recovery code.", user.Id);
            return LocalRedirect(ReturnUrl);
        }

        if (result.IsLockedOut)
        {
            _logger.LogWarning("User {UserId} locked out after failed second-factor attempts.", user.Id);
            // The two-factor cookie is useless now; send the user back to the start.
            await HttpContext.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            TempData["LoginError"] = LoginModel.FailedSignInMessage;
            return RedirectToPage("./Login", new { returnUrl = ReturnUrl });
        }

        // The code was right, so the try does not count; the step's cookie is gone with it.
        if (result is AuditingSignInManager.AccountChanged)
        {
            attempt.GiveBack();
            TempData["LoginError"] = LoginModel.AccountChangedMessage;
            return RedirectToPage("./Login", new { returnUrl = ReturnUrl });
        }

        // The box is empty for the next code: a field shows what was posted while ModelState holds it.
        ModelState.Remove($"{nameof(Input)}.{nameof(Input.Code)}");
        ModelState.AddModelError(string.Empty, UseRecoveryCode ? "That recovery code is not valid." : SecondFactorCodes.AuthenticatorRefused);
        Input.Code = string.Empty;
        return Page();
    }

    /// <inheritdoc cref="SecondFactorCodes.Authenticator"/>
    public static string NormalizeAuthenticatorCode(string code) => SecondFactorCodes.Authenticator(code);

    /// <inheritdoc cref="SecondFactorCodes.Recovery"/>
    public static string NormalizeRecoveryCode(string code) => SecondFactorCodes.Recovery(code);

    public class InputModel
    {
        [Required(ErrorMessage = "Enter the code.")]
        [StringLength(32)]
        [Display(Name = "Code")]
        public string Code { get; set; } = string.Empty;
    }
}
