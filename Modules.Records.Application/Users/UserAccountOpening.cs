using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users.Commands.CreateUserAccount;

namespace Modules.Records.Application.Users;

/// <summary>
/// Opens an account and gives it its roles, the one copy for <see cref="CreateUserAccountCommand"/> and for the first
/// administrator an agency is set up with (roadmap 1.5 PR 9): the account is made with no role and a generated temporary
/// password (D14), then its roles are checked against the account as stored and given through the role writer (roadmap 1.3
/// PR 7b, <see cref="UserRoleAssignment"/>), restricted access given under D27's Warn mode recorded first. An account whose
/// roles cannot be given is not left behind.
/// </summary>
/// <remarks>
/// The caller holds the turn to change access in the account's agencies (<see cref="LastAdministratorRule.EnterForUserAsync"/>),
/// and has checked the roles already, so that a refusal is known before an account is made.
/// </remarks>
public sealed class UserAccountOpening(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment)
{
    /// <summary>
    /// The account made and its temporary password, given here only. Throws the refusal (<see cref="UserAccountRefusals"/>), and then no
    /// account is left, but for an <see cref="AccountLeftWithoutRolesException"/>, which names it.
    /// </summary>
    public async Task<CreatedUserAccount> OpenAsync(NewUserAccount account, IReadOnlyList<string> roles, CancellationToken cancellationToken)
    {
        var created = await users.CreateAsync(account);

        // A body naming an agency that is not the administrator's to grant is refused (403), not "not found": no user is named.
        UserAccountRefusals.ThrowIfAny(created.Refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);
        if (created is not { UserId: { } id, TemporaryPassword: { } password })
            throw new InvalidOperationException("The account could not be created. Try again.");

        try
        {
            var stored = await store.FindAsync(id, cancellationToken) ?? throw UserAccountRefusals.NotFound();
            await assignment.ApplyAsync(await assignment.CheckAsync(stored, roles, stored.Agencies, cancellationToken), cancellationToken);
        }
        catch (Exception refused)
        {
            // The refusal says the account was not made, so it is not left behind with no roles (a retry would otherwise be
            // refused as a duplicate e-mail address). When it cannot be removed either, the answer says so instead.
            IReadOnlyList<UserAccountRefusal> notRemoved;
            try
            {
                notRemoved = await users.DeleteAsync(id);
            }
            catch (Exception)
            {
                notRemoved = [new UserAccountRefusal("", "")];
            }
            if (notRemoved.Count > 0)
                throw new AccountLeftWithoutRolesException(id, refused);
            throw;
        }

        return new CreatedUserAccount(id, password);
    }
}

/// <summary>An account was made, its roles could not be given (the inner exception says why), and it could not be removed again.</summary>
public sealed class AccountLeftWithoutRolesException(Guid userId, Exception refused) : InvalidOperationException(Answer, refused)
{
    public const string Answer =
        "The account was made but its roles could not be given, and it could not be removed again. Find it in the list, "
        + "and give it its roles or delete it.";

    /// <summary>The account left.</summary>
    public Guid UserId { get; } = userId;
}
