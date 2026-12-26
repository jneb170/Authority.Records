using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Common;
using QRCoder;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Authenticator-app (TOTP) enrollment and management. When <see cref="SignInSecurityOptions.RequireMfa"/>
/// is on, <see cref="Middleware.MfaEnforcementMiddleware"/> sends every session without a second factor
/// here, so this page is a plain Razor Page that works before the Blazor workspace is reachable.
/// </summary>
[Authorize]
public class MfaModel : PageModel
{
    public const string Issuer = "Authority Records";
    private const int RecoveryCodeCount = 10;

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly SignInSecurityOptions _security;
    private readonly bool _demoEnabled;
    private readonly string _demoEmail;
    private readonly ILogger<MfaModel> _logger;

    public MfaModel(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        IOptions<SignInSecurityOptions> security,
        IConfiguration configuration,
        ILogger<MfaModel> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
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

    public int RecoveryCodesLeft { get; private set; }
    public string? SharedKey { get; private set; }
    public string? QrCodeDataUri { get; private set; }

    /// <summary>Shown once, straight after they are generated, and never stored in readable form.</summary>
    public IReadOnlyList<string>? NewRecoveryCodes { get; private set; }

    public string? StatusMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl = null)
    {
        ReturnUrl = SafeReturnUrl(returnUrl);
        var user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();

        if (await MustReauthenticateAsync(user) is { } redirect)
            return redirect;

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

        // Enabling rotates the security stamp, so the current cookie would fail its next check:
        // re-issue it. The user has just proved possession of the authenticator, so the new
        // session is a multi-factor one.
        await _userManager.SetTwoFactorEnabledAsync(user, true);
        NewRecoveryCodes = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount))?.ToList();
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

        NewRecoveryCodes = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount))?.ToList();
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
        if (IsDemo(user))
            return RedirectToPage(new { returnUrl = ReturnUrl });

        // Turning two-step sign-in off and issuing a new key invalidates the old app entry and the
        // recovery codes. The fresh session has no second factor, so with RequireMfa the user stays
        // on this page until the new app is enrolled.
        await _userManager.SetTwoFactorEnabledAsync(user, false);
        await _userManager.ResetAuthenticatorKeyAsync(user);
        await _signInManager.SignInAsync(user, isPersistent: false);
        _logger.LogWarning("User {UserId} reset their authenticator app.", user.Id);

        return RedirectToPage(new { returnUrl = ReturnUrl });
    }

    /// <summary>
    /// An account that already has an authenticator, in a session that never presented it (one
    /// that began before enrollment was enforced, say), must sign in again with the second factor
    /// before it can see or change its authenticator settings (CJIS IA-5 n).
    /// </summary>
    private async Task<IActionResult?> MustReauthenticateAsync(ApplicationUser user)
    {
        if (!await _userManager.GetTwoFactorEnabledAsync(user) || SignInSecurityOptions.IsMultiFactorSession(User))
            return null;

        // The server ends this session, not the user (roadmap 1.4).
        using (AuditingSignInManager.EndingSession("the account's second factor was not presented in this session"))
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
            return;
        }

        var key = await _userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            await _userManager.ResetAuthenticatorKeyAsync(user);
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
