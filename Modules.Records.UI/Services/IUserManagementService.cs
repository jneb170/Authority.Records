using Microsoft.AspNetCore.Identity;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

public sealed record UserDto(
    string Id,
    string Email,
    string FirstName,
    string LastName,
    string FullName,
    bool IsActive,
    Guid JurisdictionId,
    Guid PrimaryAgencyId,
    List<string> Roles,
    List<Guid> AgencyIds,
    bool IsLockedOut = false,
    bool MfaEnabled = false);

/// <summary>
/// An administrator's new account (roadmap 1.5, D14): its id and the temporary password the application generated, shown once
/// to the administrator and never stored or recorded in readable form. The user must replace it at the first sign-in, within
/// <see cref="TemporaryPasswords.Lifetime"/>. Its <see cref="ToString"/> leaves the password out.
/// </summary>
public sealed record UserCreation(IdentityResult Result, string? UserId, string? TemporaryPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Result = {Result}, UserId = {UserId}, TemporaryPassword = {(TemporaryPassword is null ? "null" : "(withheld)")}");
        return true;
    }
}

/// <summary>An administrator's password reset (D14): the generated temporary password, shown once. Its <see cref="ToString"/> leaves it out.</summary>
public sealed record PasswordReset(IdentityResult Result, string? TemporaryPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Result = {Result}, TemporaryPassword = {(TemporaryPassword is null ? "null" : "(withheld)")}");
        return true;
    }
}

public interface IUserManagementService
{
    Task<List<UserDto>> GetAllAsync();
    Task<List<UserDto>> GetByJurisdictionAsync(Guid jurisdictionId);

    /// <summary>
    /// Users the signed-in admin may manage: those sharing at least one of the admin's agencies.
    /// A Super user gets every user in the jurisdiction (issue #118).
    /// </summary>
    Task<List<UserDto>> GetManageableUsersAsync(Guid jurisdictionId);

    /// <summary>The agencies the signed-in admin may grant, or null for a Super user (no limit).</summary>
    Task<IReadOnlySet<Guid>?> GetManageableAgencyIdsAsync();
    Task<UserDto?> GetByIdAsync(string userId);

    /// <summary>
    /// The user, when the signed-in administrator may manage them: they share one of the administrator's agencies, and
    /// have a home agency unless the caller is a Super user (D37). Null for a user who is missing, in no agency of the
    /// caller's, or managed by Super users only, alike, so the answer never tells one from another (classic B1a).
    /// </summary>
    Task<UserDto?> GetManageableByIdAsync(string userId);

    /// <summary>
    /// What Identity would refuse a new account for (its e-mail address, which is also its user name, taken or not a valid one),
    /// without making it (roadmap 1.5 PR 9): a success when it would refuse nothing. <see cref="CreateAsync(string, string, string, Guid, Guid, IEnumerable{string}, IEnumerable{Guid})"/>
    /// checks it again.
    /// </summary>
    Task<IdentityResult> GetNewAccountRefusalAsync(string firstName, string lastName, string email);

    /// <summary>
    /// Creates an account with a temporary password the application generates (roadmap 1.5, D14; CJIS IA-5 e), returned once
    /// in <see cref="UserCreation.TemporaryPassword"/>: the user must set their own at the first sign-in, within 7 days.
    /// </summary>
    Task<UserCreation> CreateAsync(
        string firstName, string lastName, string email,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds);

    /// <summary>
    /// Creates an account with the password the caller typed, kept only for the Super jurisdiction-administrators page until
    /// its port (classic retirement B13) generates one too. The password is temporary all the same (D14): the user must
    /// replace it at the first sign-in, within 7 days.
    /// </summary>
    Task<(IdentityResult Result, string? UserId)> CreateAsync(
        string firstName, string lastName, string email, string password,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds);
    Task<IdentityResult> UpdateAsync(
        string userId, string firstName, string lastName, string email, bool isActive,
        Guid primaryAgencyId, IEnumerable<string> roles, IEnumerable<Guid> agencyIds);

    /// <summary>
    /// Replaces the user's password with a temporary one the application generates (D14), returned once in
    /// <see cref="PasswordReset.TemporaryPassword"/>; the new security stamp signs the user out everywhere within a minute.
    /// They set their own at the next sign-in, within 7 days. No administrator chooses another user's password.
    /// </summary>
    Task<PasswordReset> ResetPasswordAsync(string userId);

    /// <summary>Ends a lockout (CJIS AC-7 administrator release) and clears the failed-attempt count.</summary>
    Task<IdentityResult> UnlockAsync(string userId);

    /// <summary>
    /// Turns off the user's authenticator app and voids its key and recovery codes, for a lost or
    /// replaced phone. Signs the user out everywhere; at their next sign-in they choose a new password
    /// (<see cref="PasswordChangeReasons.Recovery"/>, roadmap 1.5 D14) and enroll a new app.
    /// </summary>
    Task<IdentityResult> ResetMfaAsync(string userId);

    /// <summary>
    /// True for the shared demo account and per-visitor demo accounts. While the demo runs their passwords are not reset
    /// (the shared one's is public, a visitor has none); with the demo off they are ordinary accounts.
    /// </summary>
    Task<bool> IsDemoAccountAsync(string userId);
    Task<IdentityResult> DeleteAsync(string userId);
    Task<List<string>> GetAvailableRolesAsync();
    Task<List<Agency>> GetAgenciesForUserAsync(string userId);
}
