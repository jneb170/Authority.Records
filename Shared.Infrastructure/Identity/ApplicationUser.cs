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
    /// 1.5, D14), or null. Set by an administrator's create, password reset or second-factor reset, by the Super bootstrap,
    /// and by a sign-in with a password that is on the banned list or too old (<see cref="PasswordRecheck"/>); cleared by the
    /// user's new password on <c>/account/set-password</c>.
    /// </summary>
    public string? PasswordChangeRequired { get; set; }

    /// <summary>
    /// When the user last set their own password (D14), which <c>PasswordMaxAgeDays</c> counts from. Null until they first do; an
    /// account whose password is from before the date was kept gets its next sign-in's time, so its age counts from then.
    /// </summary>
    public DateTime? PasswordChangedUtc { get; set; }

    /// <summary>When the <see cref="PasswordChangeReasons.Temporary"/> password stops working (D14); null for any other password.</summary>
    public DateTime? TemporaryPasswordExpiresUtc { get; set; }

    /// <summary>
    /// The 30-second step (Unix time / 30) of the last authenticator code the account used (roadmap 1.5 PR 5a, D12): only a
    /// later step's code is accepted. Null when none of its authenticator's codes was used. Stored only by
    /// <see cref="RecordsAuthenticatorTokenProvider"/>'s conditional update, never by a save of the account, so the value read
    /// here may be older than the database's: decide nothing by it.
    /// </summary>
    public long? LastAuthenticatorStep { get; private set; }

    /// <summary>
    /// When a sign-in last found the password not on the banned list (roadmap 1.5, D14; CJIS IA-5(1)(a)(1)), and in
    /// <see cref="PasswordListVersion"/> which list that was: the next look comes with another list, with another password (a later
    /// <see cref="PasswordChangedUtc"/>) or after <see cref="PasswordRecheck.RecheckAfter"/>. Null when none has looked yet.
    /// Stored only by <see cref="PasswordRecheck"/>'s conditional update, never by a save of the account.
    /// </summary>
    public DateTime? PasswordListCheckedUtc { get; private set; }

    /// <summary>
    /// The <see cref="BannedPasswords.BannedPasswordList.Version"/> the password was last compared with, and was not on; with
    /// "+range" after it when the Pwned Passwords range API answered too.
    /// </summary>
    public string? PasswordListVersion { get; private set; }

    public string FullName => $"{FirstName} {LastName}".Trim();
}
