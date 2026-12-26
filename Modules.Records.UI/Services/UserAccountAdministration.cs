using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users;

namespace Modules.Records.UI.Services;

/// <summary>
/// The requests' way into user administration (classic B1a, <see cref="IUserAccountAdministration"/>): the user service the
/// classic Users page called (removed in classic B1b), so <c>/api/v1/users</c> keeps one copy of every rule, and its caller
/// is the signed-in user of the request (<see cref="UserAdministrationCaller"/>). It turns the service's answers into the port's:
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
    public async Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId)
    {
        // The service lists every user who shares an agency with the caller, a jurisdiction administrator (no home agency)
        // among them; only a Super user manages those (D37), so anyone else is not shown one that GET /{id} answers 404 for.
        // Nor one who shares with the caller only agencies where the caller does not hold admin.users (Q1 of 13 December).
        var reach = await users.GetManageableAgencyIdsAsync();
        return (await users.GetManageableUsersAsync(jurisdictionId))
            .Where(u => reach is null
                        || (u.PrimaryAgencyId != Guid.Empty && u.AgencyIds.Append(u.PrimaryAgencyId).Any(reach.Contains)))
            .Select(ToDto).OfType<ManagedUserDto>().ToList();
    }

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

    public async Task<IReadOnlyList<UserAccountRefusal>> GetNewAccountRefusalsAsync(string firstName, string lastName, string email) =>
        Refusals(await users.GetNewAccountRefusalAsync(firstName, lastName, email));

    public async Task<UserAccountCreation> CreateAsync(NewUserAccount account)
    {
        // No role: the create request gives them through the role writer once the account exists (1.3 PR 7b).
        var created = await users.CreateAsync(
            account.FirstName, account.LastName, account.Email, account.JurisdictionId, account.PrimaryAgencyId,
            [], account.AgencyIds);
        return new UserAccountCreation(
            Refusals(created.Result),
            Guid.TryParse(created.UserId, out var id) ? id : null,
            created.TemporaryPassword);
    }

    public async Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes)
    {
        // A read user's agencyIds include agencies outside the caller's, which the service keeps as they are but refuses
        // when a body names them: drop those the user already belongs to, so sending back what was read is no refusal. An
        // agency outside the caller's that the user is not in yet is still sent, and still refused.
        var current = await users.GetByIdAsync(Id(userId));
        var agencyIds = changes.AgencyIds;
        if (await users.GetManageableAgencyIdsAsync() is { } manageable && current is not null)
            agencyIds = agencyIds.Where(a => manageable.Contains(a) || !current.AgencyIds.Contains(a)).ToList();

        // The user's roles as they are: the update request changes them through the role writer after this save (1.3 PR 7b).
        return Refusals(await users.UpdateAsync(
            Id(userId), changes.FirstName, changes.LastName, changes.Email, changes.IsActive, changes.PrimaryAgencyId,
            current?.Roles ?? [], agencyIds));
    }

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
