using Modules.Records.Application.Users;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// User administration as the requests under <c>Users/</c> reach it (classic B1a): a port over the user service the classic
/// Users page called (removed in classic B1b; the React Users screen sends these requests), so every rule has one copy (the
/// agency boundary of #118 within the agencies where the caller holds <c>admin.users</c> (Q1 of 13 December), the D37 grant of
/// an agency added to a user who holds roles, Super-only users, account takeover, the Warn-mode row written before a change,
/// the demo account's password). A user's roles are written through the role writer instead (<see cref="IUserRoleStore"/>,
/// roadmap 1.3 PR 7b). The caller is the signed-in user of the API request, or of the
/// circuit, for a Super page. A refusal comes back as a code
/// and a text (<see cref="UserAccountRefusal"/>), never an Identity type, which this layer does not reference; the requests
/// throw it (<see cref="UserAccountRefusals"/>), so the pipeline records it as refused.
/// </summary>
public interface IUserAccountAdministration
{
    /// <summary>
    /// The users the caller manages in <paramref name="jurisdictionId"/>: those who share one of the agencies where the caller
    /// holds <c>admin.users</c> (#118, Q1),
    /// leaving out, for anyone but a Super user, those with no home agency (managed by Super users only, D37).
    /// </summary>
    Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId);

    /// <summary>
    /// The user when the caller manages them; null for a user who is missing, in none of the agencies where the caller holds
    /// <c>admin.users</c> (Q1), or managed
    /// by Super users only (no home agency, D37), alike.
    /// </summary>
    Task<ManagedUserDto?> FindManageableAsync(Guid userId);

    /// <summary>Every role a user can be given here: all but Super. Giving one the caller does not hold is refused at save (D37).</summary>
    Task<IReadOnlyList<string>> GetAssignableRolesAsync();

    /// <summary>
    /// The agencies of <paramref name="jurisdictionId"/>, each saying whether the caller may grant it (one of their own where
    /// they hold <c>admin.users</c>, #118 and Q1).
    /// </summary>
    Task<IReadOnlyList<UserAgencyOptionDto>> GetAgencyOptionsAsync(Guid jurisdictionId);

    /// <summary>
    /// Why an account with this name and e-mail address could not be made, for what it says of itself: an address already taken, or
    /// one that is no user name. Empty when nothing does. Makes nothing, and says nothing of the agencies or roles it would have;
    /// <see cref="CreateAsync"/> checks it all again. For an act that must know before it does something else (roadmap 1.5 PR 9).
    /// </summary>
    Task<IReadOnlyList<UserAccountRefusal>> GetNewAccountRefusalsAsync(string firstName, string lastName, string email);

    /// <summary>
    /// Creates the account, with no role, and a temporary password the application generates (roadmap 1.5, D14), returned once.
    /// </summary>
    Task<UserAccountCreation> CreateAsync(NewUserAccount account);

    /// <summary>
    /// Saves every field of <paramref name="changes"/>, the user's roles kept as they are; an agency outside the caller's that
    /// the user already belongs to is kept as it is, whether the changes name it or not. Empty when it was saved.
    /// </summary>
    Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes);

    /// <summary>Replaces the user's password with a generated temporary one (D14), returned once.</summary>
    Task<UserPasswordReset> ResetPasswordAsync(Guid userId);

    /// <summary>Ends a lockout and clears the failed-attempt count (CJIS AC-7). Empty when it was done.</summary>
    Task<IReadOnlyList<UserAccountRefusal>> UnlockAsync(Guid userId);

    /// <summary>Turns off the user's authenticator app and voids its key (a lost phone); ends their sessions. Empty when it was done.</summary>
    Task<IReadOnlyList<UserAccountRefusal>> ResetAuthenticatorAsync(Guid userId);

    /// <summary>Deletes the account and its agency memberships. Empty when it was done.</summary>
    Task<IReadOnlyList<UserAccountRefusal>> DeleteAsync(Guid userId);

    /// <summary>
    /// True for the shared demo sign-in account or a demo visitor's account while the demo runs; with the demo off they
    /// are ordinary accounts.
    /// </summary>
    Task<bool> IsProtectedDemoAccountAsync(Guid userId);
}

/// <summary>Why user administration refused a change: a stable code (<c>RoleNotHeld</c>, <c>OutsideAgency</c>, Identity's <c>DuplicateUserName</c>) and the text the Users page shows.</summary>
public sealed record UserAccountRefusal(string Code, string Message);

/// <summary>
/// A new account: names and e-mail trimmed, the home agency and the other agencies. It opens with no role: the create
/// request gives its roles through the role writer (<c>UserRoleAssignment</c>, roadmap 1.3 PR 7b).
/// </summary>
public sealed record NewUserAccount(
    string FirstName,
    string LastName,
    string Email,
    Guid JurisdictionId,
    Guid PrimaryAgencyId,
    IReadOnlyList<Guid> AgencyIds);

/// <summary>
/// Every field of the account the Users page's Save writes but its roles, which the update request changes through the role
/// writer (<c>UserRoleAssignment</c>, roadmap 1.3 PR 7b): a field left out is cleared, as the page's form would send it.
/// </summary>
public sealed record UserAccountChanges(
    string FirstName,
    string LastName,
    string Email,
    bool IsActive,
    Guid PrimaryAgencyId,
    IReadOnlyList<Guid> AgencyIds);

/// <summary>
/// A create: the refusals, or the new account's id and its temporary password, shown once and never stored or recorded
/// readable (D14). Its <see cref="object.ToString"/> leaves the password out.
/// </summary>
public sealed record UserAccountCreation(IReadOnlyList<UserAccountRefusal> Refusals, Guid? UserId, string? TemporaryPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Refusals = {Refusals.Count}, UserId = {UserId}, TemporaryPassword = {(TemporaryPassword is null ? "null" : "(withheld)")}");
        return true;
    }
}

/// <summary>A password reset: the refusals, or the temporary password, shown once (D14). Its <see cref="object.ToString"/> leaves it out.</summary>
public sealed record UserPasswordReset(IReadOnlyList<UserAccountRefusal> Refusals, string? TemporaryPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Refusals = {Refusals.Count}, TemporaryPassword = {(TemporaryPassword is null ? "null" : "(withheld)")}");
        return true;
    }
}
