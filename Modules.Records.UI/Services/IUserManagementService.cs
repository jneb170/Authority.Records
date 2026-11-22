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
    Task<(IdentityResult Result, string? UserId)> CreateAsync(
        string firstName, string lastName, string email, string password,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds);
    Task<IdentityResult> UpdateAsync(
        string userId, string firstName, string lastName, string email, bool isActive,
        Guid primaryAgencyId, IEnumerable<string> roles, IEnumerable<Guid> agencyIds);
    Task<IdentityResult> ResetPasswordAsync(string userId, string newPassword);
    Task<IdentityResult> ChangePasswordAsync(string userId, string currentPassword, string newPassword);

    /// <summary>Ends a lockout (CJIS AC-7 administrator release) and clears the failed-attempt count.</summary>
    Task<IdentityResult> UnlockAsync(string userId);

    /// <summary>
    /// Turns off the user's authenticator app and voids its key and recovery codes, for a lost or
    /// replaced phone. Signs the user out everywhere; they enroll a new app at their next sign-in.
    /// </summary>
    Task<IdentityResult> ResetMfaAsync(string userId);

    /// <summary>True for the shared demo account and per-visitor demo accounts, which can't change passwords.</summary>
    Task<bool> IsDemoAccountAsync(string userId);
    Task<IdentityResult> DeleteAsync(string userId);
    Task<List<string>> GetAvailableRolesAsync();
    Task<List<Agency>> GetAgenciesForUserAsync(string userId);
}
