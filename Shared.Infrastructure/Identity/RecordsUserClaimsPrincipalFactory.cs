using Modules.Records.Application.Abstractions;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.Identity;

public sealed class RecordsUserClaimsPrincipalFactory
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>
{
    /// <summary>Claim carrying <see cref="ApplicationUser.FullName"/> ("First Last").</summary>
    public const string FullNameClaimType = "fullname";

    public RecordsUserClaimsPrincipalFactory(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager,
        IOptions<IdentityOptions> optionsAccessor)
        : base(userManager, roleManager, optionsAccessor) { }

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);

        // Display name for the header, home page greeting and demo banner. Without it the UI fell back
        // to ClaimTypes.Name, which is the email address (issue #100).
        if (!string.IsNullOrWhiteSpace(user.FullName))
            identity.AddClaim(new Claim(FullNameClaimType, user.FullName));

        // Roadmap 1.5 (D14): while the account must set a new password, its session is confined to /account/set-password
        // (MustChangePasswordMiddleware). From the account each time the principal is made, so the cookie issued again
        // after the new password, and each re-check of the security stamp, follow it.
        if (!string.IsNullOrEmpty(user.PasswordChangeRequired))
            identity.AddClaim(new Claim(PasswordChangeReasons.ClaimType, user.PasswordChangeRequired));

        // Super users manage jurisdictions/admins only — no tenant context needed
        var roles = await UserManager.GetRolesAsync(user);
        if (roles.Contains(RoleNames.Super))
            return identity;

        identity.AddClaim(new Claim("jurisdiction", user.JurisdictionId.ToString()));
        identity.AddClaim(new Claim("agency", user.AgencyId.ToString()));

        return identity;
    }
}
