using Microsoft.AspNetCore.Identity;

namespace Shared.Infrastructure.Identity;

public sealed class ApplicationUser : IdentityUser
{
    public Guid JurisdictionId { get; set; }
    public Guid AgencyId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Why the account must set a new password before it may do anything else (<see cref="PasswordChangeReasons"/>; roadmap
    /// 1.5, D14), or null. Set by an administrator's create, password reset or second-factor reset and by the Super
    /// bootstrap; cleared by the user's new password on <c>/account/set-password</c>.
    /// </summary>
    public string? PasswordChangeRequired { get; set; }

    /// <summary>When the user last set their own password (D14); null until they first do, or for an account made before 1.5 PR 6b.</summary>
    public DateTime? PasswordChangedUtc { get; set; }

    /// <summary>When the <see cref="PasswordChangeReasons.Temporary"/> password stops working (D14); null for any other password.</summary>
    public DateTime? TemporaryPasswordExpiresUtc { get; set; }

    public string FullName => $"{FirstName} {LastName}".Trim();
}
