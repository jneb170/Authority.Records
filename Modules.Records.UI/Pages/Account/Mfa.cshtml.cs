using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Privileged;
using QRCoder;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Authenticator-app (TOTP) enrollment and management. When <see cref="SignInSecurityOptions.RequireMfa"/>
/// is on, <see cref="Middleware.MfaEnforcementMiddleware"/> sends every session without a second factor
/// here, so this page is a plain Razor Page that works before the Blazor workspace is reachable.
/// </summary>
/// <remarks>
/// Replacing what the account signs in with, its app or its recovery codes, takes a password given recently, by the rule of an
/// administrator's change (<see cref="PrivilegedFunctionCheck"/>, roadmap 1.5 PR 7b; CJIS IA-5 n): whoever sits down at a session
/// left open could otherwise set up an app of their own. The password is given on <see cref="UnlockModel"/>'s page, which holds the
/// limits on wrong tries and the lockout. Setting up the first app asks for nothing more: the sign-in that leads here gave it.
/// Nor does finishing a replacement, which only the session it was asked for in, or a new sign-in, can do.
/// The browser keeps no copy of the page, so its Back button does not show the recovery codes or the key again.
/// </remarks>
[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class MfaModel : PageModel
{
    public const string PagePath = "/account/mfa";
    public const string Issuer = "Authority Records";

    /// <summary>The <c>EventType</c> of the row for a change refused here.</summary>
    public const string AuditStep = "AuthenticatorPage";

    private const int RecoveryCodeCount = 10;
    private const string NotSavedKey = "MfaNotSaved";

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly PrivilegedFunctionCheck _passwordCheck;
    private readonly SignInAuditRecorder _audit;
    private readonly SignInSecurityOptions _security;
    private readonly bool _demoEnabled;
    private readonly string _demoEmail;
    private readonly ILogger<MfaModel> _logger;

    public MfaModel(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        PrivilegedFunctionCheck passwordCheck,
        SignInAuditRecorder audit,
        IOptions<SignInSecurityOptions> security,
        IConfiguration configuration,
        ILogger<MfaModel> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _passwordCheck = passwordCheck;
        _audit = audit;
        _security = security.Value;
        _demoEnabled = Demo.DemoSignIn.IsOffered(configuration);
        _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);
        _logger = logger;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; set; }
    public bool IsDemoAccount { get; private set; }
    public bool IsEnabled { get; private set; }

    /// <summary>The account must enroll before it can use the workspace.</summary>
    public bool IsRequired { get; private set; }

    /// <summary>The password must be given again before the app or the recovery codes can be replaced: the page offers that first.</summary>
    public bool IsPasswordNeeded { get; private set; }

    /// <summary>A change was asked for and refused, because the password was not given recently.</summary>
    public bool IsChangeRefused { get; private set; }

    /// <summary>Where the password is given, and back here.</summary>
    public string PasswordAddress => QueryHelpers.AddQueryString(UnlockModel.PagePath, "returnUrl",
        QueryHelpers.AddQueryString(PagePath, "returnUrl", ReturnUrl ?? "/"));

    public int RecoveryCodesLeft { get; private set; }

    /// <summary>The key to set the app up with; null when a first one could not be saved.</summary>
    public string? SharedKey { get; private set; }
    public string? QrCodeDataUri { get; private set; }

    /// <summary>Shown once, straight after they are generated, and never stored in readable form.</summary>
    public IReadOnlyList<string>? NewRecoveryCodes { get; private set; }

    public string? StatusMessage { get; private set; }

    /// <summary>Said once, after a change that could not be saved. What the account has now is what the page shows.</summary>
    public string? NotSavedMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();

        if (await MustReauthenticateAsync(user) is { } redirect)
            return redirect;

        NotSavedMessage = TempData[NotSavedKey] as string;
        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostEnableAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();
        if (IsDemo(user) || await _userManager.GetTwoFactorEnabledAsync(user))
            return RedirectToPage(new { returnUrl = ReturnUrl });
        if (await MustReauthenticateAsync(user) is { } redirect)
            return redirect;

        if (!ModelState.IsValid)
        {
            await LoadAsync(user);
            return Page();
        }

        var code = LoginMfaModel.NormalizeAuthenticatorCode(Input.Code);
        var valid = await _userManager.VerifyTwoFactorTokenAsync(
            user, _userManager.Options.Tokens.AuthenticatorTokenProvider, code);
        if (!valid)
        {
            // The box is empty for the next code: a field shows what was posted while ModelState holds it.
            ModelState.Remove($"{nameof(Input)}.{nameof(Input.Code)}");
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Code)}", SecondFactorCodes.AuthenticatorRefused);
            Input.Code = string.Empty;
            await LoadAsync(user);
            return Page();
        }

        // The recovery codes first: they work only once two-step sign-in is on, so whatever stops this halfway, an app is never
        // set up beside the codes of the one it replaces.
        var codes = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount))?.ToList();
        if (codes is null || !(await _userManager.SetTwoFactorEnabledAsync(user, true)).Succeeded)
            return await NotSavedAsync("setting up an authenticator app", "Your authenticator app could not be set up. Enter the next code it shows.");
        NewRecoveryCodes = codes;

        // Enabling rotates the security stamp, so the current cookie would fail its next check:
        // re-issue it. The user has just proved possession of the authenticator, so the new
        // session is a multi-factor one.
        await _signInManager.SignInWithClaimsAsync(user, isPersistent: false, [MfaClaim()]);
        _logger.LogInformation("User {UserId} enrolled an authenticator app.", user.Id);

        StatusMessage = "Your authenticator app is set up. Two-step sign-in is now on for your account.";
        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostRecoveryCodesAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();
        if (await MustReauthenticateAsync(user) is { } redirect)
            return redirect;
        if (!await _userManager.GetTwoFactorEnabledAsync(user))
            return RedirectToPage(new { returnUrl = ReturnUrl });

        const string asked = "new recovery codes";
        var saved = await WithPasswordAsync(asked, async () =>
        {
            NewRecoveryCodes = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount))?.ToList();
            return NewRecoveryCodes is not null;
        });
        if (saved is null)
            return await RefusedAsync(user);
        // Not which codes work: what saved the account first may have been the same change, from another tab.
        if (saved is false)
            return await NotSavedAsync(asked, "New recovery codes could not be saved. Generate them again, so you know which codes work.");
        _logger.LogInformation("User {UserId} generated new recovery codes.", user.Id);

        StatusMessage = "New recovery codes generated. The old ones no longer work.";
        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostResetAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();
        if (await MustReauthenticateAsync(user) is { } redirect)
            return redirect;
        // With no app set up there is none to replace: the page shows the key to set one up with.
        if (IsDemo(user) || !await _userManager.GetTwoFactorEnabledAsync(user))
            return RedirectToPage(new { returnUrl = ReturnUrl });

        // Turning two-step sign-in off and issuing a new key invalidates the old app entry and the
        // recovery codes. The fresh session has no second factor, so with RequireMfa the user stays
        // on this page until the new app is enrolled. Both are one save, the key's, so neither happens without the other.
        const string asked = "a different authenticator app";
        var saved = await WithPasswordAsync(asked, async () =>
        {
            user.TwoFactorEnabled = false;
            if (!(await _userManager.ResetAuthenticatorKeyAsync(user)).Succeeded)
                return false;
            await _signInManager.SignInAsync(user, isPersistent: false);
            return true;
        });
        if (saved is null)
            return await RefusedAsync(user);
        if (saved is false)
            return await NotSavedAsync(asked, "That change could not be saved. If this page still says two-step sign-in is on, try again.");
        _logger.LogWarning("User {UserId} reset their authenticator app.", user.Id);

        return RedirectToPage(new { returnUrl = ReturnUrl });
    }

    /// <summary>
    /// Makes <paramref name="change"/> when the password was given recently, and returns what it returned: false when nothing was
    /// saved, which leaves the password good for another try. Null, with nothing changed and the refusal's row written, when it was
    /// not given recently. So too for a session that locked or ended since the request began: the page for the password tells the
    /// person which.
    /// </summary>
    private async Task<bool?> WithPasswordAsync(string asked, Func<Task<bool>> change)
    {
        try
        {
            return await _passwordCheck.RunAsync(change, HttpContext.RequestAborted, saysNo: saved => !saved);
        }
        catch (Exception refusal) when (refusal is ReauthenticationRequiredException or SessionLockedException or SessionEndedException)
        {
            var why = refusal switch
            {
                SessionLockedException => "session locked",
                SessionEndedException => "session ended",
                _ => "password not confirmed",
            };
            await _audit.RecordAsync(AuthenticationActions.ReauthenticationRequired, AuditStep, User, $"Refused ({why}): {asked}.");
            return null;
        }
    }

    /// <summary>
    /// The account's save was refused, as when another request saved it at that moment. The page is loaded again, so it shows what
    /// is stored and not what was meant to be.
    /// </summary>
    private async Task<RedirectToPageResult> NotSavedAsync(string asked, string message)
    {
        await _audit.RecordAsync(AuthenticationActions.AuthenticatorNotChanged, AuditStep, User, $"Not saved: {asked}.");
        TempData[NotSavedKey] = message;
        return RedirectToPage(new { returnUrl = ReturnUrl });
    }

    private async Task<PageResult> RefusedAsync(ApplicationUser user)
    {
        IsChangeRefused = true;
        await LoadAsync(user);
        return Page();
    }

    /// <summary>
    /// An account that already has an authenticator, in a session that never presented it (one
    /// that began before enrollment was enforced, say), must sign in again with the second factor
    /// before it can see or change its authenticator settings (CJIS IA-5 n). So must a session that presented an
    /// authenticator the account no longer has, replaced in another session or reset by an administrator: its cookie holds for
    /// up to a minute more, in which it could otherwise read the new key and set the app up, with no password given.
    /// </summary>
    private async Task<IActionResult?> MustReauthenticateAsync(ApplicationUser user)
    {
        var enabled = await _userManager.GetTwoFactorEnabledAsync(user);
        if (enabled == SignInSecurityOptions.IsMultiFactorSession(User) || (!enabled && IsDemo(user)))
            return null;

        if (!enabled)
            TempData["LoginError"] = "Your authenticator app is no longer set up. Sign in again to set one up.";
        // The server ends this session, not the user (roadmap 1.4).
        using (AuditingSignInManager.EndingSession(enabled
                   ? "the account's second factor was not presented in this session"
                   : "the second factor this session presented is no longer the account's"))
            await _signInManager.SignOutAsync();
        return RedirectToPage("./Login", new { returnUrl = ReturnUrl });
    }

    private async Task LoadAsync(ApplicationUser user)
    {
        IsDemoAccount = IsDemo(user);
        IsEnabled = await _userManager.GetTwoFactorEnabledAsync(user);
        IsRequired = SignInHostSettings.RequiresSecondFactor(HttpContext, _security) && !IsDemoAccount && !SignInSecurityOptions.IsMultiFactorSession(User);

        if (IsDemoAccount)
            return;

        if (IsEnabled)
        {
            RecoveryCodesLeft = await _userManager.CountRecoveryCodesAsync(user);
            IsPasswordNeeded = await _passwordCheck.IsPasswordNeededAsync(HttpContext.RequestAborted);
            return;
        }

        var key = await _userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            // Not saved, as when another tab made the first key at that moment: the page asks to be loaded again.
            if (!(await _userManager.ResetAuthenticatorKeyAsync(user)).Succeeded)
                return;
            key = await _userManager.GetAuthenticatorKeyAsync(user);

            // ResetAuthenticatorKeyAsync rotates the security stamp; keep this session valid.
            await _signInManager.RefreshSignInAsync(user);
        }

        SharedKey = FormatKey(key!);
        var uri = AuthenticatorUri(user.Email ?? user.UserName ?? user.Id, key!);
        using var qrData = new QRCodeGenerator().CreateQrCode(uri, QRCodeGenerator.ECCLevel.Q);
        QrCodeDataUri = "data:image/png;base64," + Convert.ToBase64String(new PngByteQRCode(qrData).GetGraphic(6));
    }

    /// <summary>A demo account, while the server runs the demo. With the demo off it is an ordinary one and enrols here (D16).</summary>
    private bool IsDemo(ApplicationUser user)
        => _demoEnabled && (DemoUserMatching.IsDemoPrincipal(User, _demoEmail) || DemoUserMatching.IsDemoEmail(user.Email, _demoEmail));

    private string SafeReturnUrl(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Content("~/");

    private static Claim MfaClaim() => new(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue);

    /// <summary>The key in groups of four, which is how people type it into an app.</summary>
    public static string FormatKey(string key)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(key.AsSpan(i, Math.Min(4, key.Length - i)));
        }
        return sb.ToString().ToLowerInvariant();
    }

    /// <summary>Key URI format understood by authenticator apps (Microsoft, Google, Authy, 1Password ...).</summary>
    public static string AuthenticatorUri(string accountName, string key)
        => $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(accountName)}" +
           $"?secret={key}&issuer={Uri.EscapeDataString(Issuer)}&digits=6";

    public class InputModel
    {
        [Required(ErrorMessage = "Enter the code from your authenticator app.")]
        [StringLength(8, MinimumLength = 6, ErrorMessage = "The code is 6 digits.")]
        [Display(Name = "Code")]
        public string Code { get; set; } = string.Empty;
    }
}
