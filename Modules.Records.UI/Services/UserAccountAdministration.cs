using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users;

namespace Modules.Records.UI.Services;

/// <summary>
/// The requests' way into user administration (classic B1a, <see cref="IUserAccountAdministration"/>): the same user service
/// the classic Users page calls, so the page and <c>/api/v1/users</c> share one copy of every rule, and its caller is the
/// signed-in user of the request (<see cref="UserAdministrationCaller"/>). It turns the service's answers into the port's:
/// an Identity refusal into a code and a text, a missing user into <see cref="UserAccountRefusals.NotFoundCode"/>. It decides
/// nothing but whether the demo is on, as the service decides it for a reset.
/// </summary>
/// <remarks>
/// Called inside a MediatR request, so the service's recording proxy leaves the row to the request's (roadmap 1.4, D4).
/// </remarks>
public sealed class UserAccountAdministration(
    IUserManagementService users,
    IAgencyManagementService agencies,
    IConfiguration configuration) : IUserAccountAdministration
{
    public async Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId) =>
        (await users.GetManageableUsersAsync(jurisdictionId)).Select(ToDto).OfType<ManagedUserDto>().ToList();

    public async Task<ManagedUserDto?> FindManageableAsync(Guid userId) =>
        await users.GetManageableByIdAsync(Id(userId)) is { } user ? ToDto(user) : null;

    public async Task<IReadOnlyList<string>> GetAssignableRolesAsync() => await users.GetAvailableRolesAsync();

    public async Task<IReadOnlyList<UserAgencyOptionDto>> GetAgencyOptionsAsync(Guid jurisdictionId)
    {
        // As the Users page builds its form: every agency of the jurisdiction, and those the caller may grant (null: no limit).
        var manageable = await users.GetManageableAgencyIdsAsync();
        return (await agencies.GetByJurisdictionAsync(jurisdictionId))
            .Select(a => new UserAgencyOptionDto(a.Id, a.Name, a.Code, a.IsActive, manageable is null || manageable.Contains(a.Id)))
            .ToList();
    }

    public async Task<UserAccountCreation> CreateAsync(NewUserAccount account)
    {
        var created = await users.CreateAsync(
            account.FirstName, account.LastName, account.Email, account.JurisdictionId, account.PrimaryAgencyId,
            account.Roles, account.AgencyIds);
        return new UserAccountCreation(
            Refusals(created.Result),
            Guid.TryParse(created.UserId, out var id) ? id : null,
            created.TemporaryPassword);
    }

    public async Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes) =>
        Refusals(await users.UpdateAsync(
            Id(userId), changes.FirstName, changes.LastName, changes.Email, changes.IsActive, changes.PrimaryAgencyId,
            changes.Roles, changes.AgencyIds));

    public async Task<UserPasswordReset> ResetPasswordAsync(Guid userId)
    {
        var reset = await users.ResetPasswordAsync(Id(userId));
        return new UserPasswordReset(Refusals(reset.Result), reset.TemporaryPassword);
    }

    public async Task<IReadOnlyList<UserAccountRefusal>> UnlockAsync(Guid userId) => Refusals(await users.UnlockAsync(Id(userId)));

    public async Task<IReadOnlyList<UserAccountRefusal>> ResetAuthenticatorAsync(Guid userId) => Refusals(await users.ResetMfaAsync(Id(userId)));

    public async Task<IReadOnlyList<UserAccountRefusal>> DeleteAsync(Guid userId) => Refusals(await users.DeleteAsync(Id(userId)));

    /// <summary>While the demo runs (<c>Demo:Enabled</c>, on unless set off), as the service's reset decides it.</summary>
    public async Task<bool> IsProtectedDemoAccountAsync(Guid userId) =>
        configuration.GetValue("Demo:Enabled", true) && await users.IsDemoAccountAsync(Id(userId));

    /// <summary>An account's id as Identity stores it: a GUID, lower case, with hyphens.</summary>
    private static string Id(Guid userId) => userId.ToString("D");

    private static IReadOnlyList<UserAccountRefusal> Refusals(IdentityResult result) =>
        result.Succeeded
            ? []
            : result.Errors.Select(e => new UserAccountRefusal(
                    string.IsNullOrEmpty(e.Code) && e.Description == UserAccountRefusals.NotFoundMessage ? UserAccountRefusals.NotFoundCode : e.Code ?? "",
                    e.Description))
                .DefaultIfEmpty(new UserAccountRefusal("", "The change was not made."))
                .ToList();

    /// <summary>The service's user, or null for one whose id is not a GUID (none is: Identity makes them).</summary>
    private static ManagedUserDto? ToDto(UserDto user) =>
        Guid.TryParse(user.Id, out var id)
            ? new ManagedUserDto(id, user.Email, user.FirstName, user.LastName, user.FullName, user.IsActive, user.PrimaryAgencyId,
                user.Roles, user.AgencyIds, user.IsLockedOut, user.MfaEnabled)
            : null;
}
