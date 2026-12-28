using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Cookie security-stamp validator that, besides the usual stamp comparison, rejects
/// principals whose user can no longer sign in (e.g. deactivated, see
/// <see cref="ActiveUserConfirmation"/>).
/// </summary>
/// <remarks>
/// Deactivation also rotates the security stamp, which on its own invalidates the cookie.
/// The extra <see cref="SignInManager{TUser}.CanSignInAsync"/> check covers a user whose
/// <c>IsActive</c> flag changed without a stamp rotation (e.g. edited directly in the database).
/// </remarks>
public sealed class ActiveUserSecurityStampValidator : SecurityStampValidator<ApplicationUser>
{
    /// <summary>
    /// How often an authenticated session is re-checked against the user store (cookie
    /// security-stamp validation and Blazor circuit revalidation). Bounds how long a
    /// deactivated user keeps access. Identity's default is 30 minutes.
    /// </summary>
    public static readonly TimeSpan ValidationInterval = TimeSpan.FromMinutes(1);

    private readonly IOptions<DemoModeOptions> _demoMode;
    private readonly IServiceProvider _services;

    public ActiveUserSecurityStampValidator(
        IOptions<SecurityStampValidatorOptions> options,
        SignInManager<ApplicationUser> signInManager,
        ILoggerFactory logger,
        IOptions<DemoModeOptions> demoMode,
        IServiceProvider services)
        : base(options, signInManager, logger)
    {
        _demoMode = demoMode;
        _services = services;
    }

    /// <summary>
    /// A rejected principal is signed out by the base check; marking it first lets <see cref="AuditingSignInManager"/>
    /// record that sign-out as a revoked session, not as the user's own (roadmap 1.4).
    /// </summary>
    /// <remarks>
    /// The base check has the cookie issued again with the answer. Not for a demo visitor, who may change role meanwhile: the
    /// browser then holds the new session's cookie, of the same name, and an answer that comes late would put the ended one's back
    /// (<see cref="SessionEndReasons.DemoRoleChanged"/>). Their cookie stays as it was issued, and from its second minute each
    /// request checks the account.
    /// </remarks>
    public override async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        using (AuditingSignInManager.RevokingSession(context.Principal))
            await base.ValidateAsync(context);

        if (context.ShouldRenew && _demoMode.Value.Enabled && DemoUserMatching.IsDemoPrincipal(context.Principal, DemoEmail))
            context.ShouldRenew = false;
    }

    private string DemoEmail => DemoUserMatching.ResolveDemoEmail(
        _services.GetService<IConfiguration>()?[DemoUserMatching.LoginEmailConfigKey]);

    protected override async Task<ApplicationUser?> VerifySecurityStamp(ClaimsPrincipal? principal)
    {
        var user = await base.VerifySecurityStamp(principal);
        if (user is null)
            return null;

        return await SignInManager.CanSignInAsync(user) ? user : null;
    }
}
