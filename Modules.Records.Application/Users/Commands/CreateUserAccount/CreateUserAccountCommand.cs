using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Commands.CreateUserAccount;

/// <summary>
/// Opens an account (classic B1a, <c>POST /api/v1/users</c>), as the Users page's Save does for a new user: in the
/// administrator's own jurisdiction (never one the body names), with a home agency and further agencies the administrator
/// belongs to and holds <c>admin.users</c> in (#118, the owner's Q1 of 13 December), and roles whose permissions the
/// administrator holds in each of them (D37), given through the role writer once the account exists (roadmap 1.3 PR 7b,
/// <see cref="UserRoleAssignment"/>), checked before it is made; restricted access given under D27's Warn mode is recorded
/// first, and an account whose roles cannot be given is not left behind. The application generates the password (roadmap 1.5, D14), answered once and
/// never kept readable; the user replaces it at the first sign-in, within 7 days.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record CreateUserAccountCommand(
    [property: AuditRedact(AuditMask.Omit)] string FirstName,
    [property: AuditRedact(AuditMask.Omit)] string LastName,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Email)] string Email,
    Guid PrimaryAgencyId,
    [property: AuditKeep] IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> AgencyIds) : IRequest<CreatedUserAccount>;

/// <summary>
/// The new account and its temporary password, shown once (D14): the answer carries it, no audit row, log or later read
/// does. Its <see cref="object.ToString"/> leaves the password out.
/// </summary>
public sealed record CreatedUserAccount(Guid Id, string TemporaryPassword) : IAuditSubjects
{
    /// <summary>The account made, so a create's row names it as the administration proxy's row did.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.User, Id)];

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Id = {Id}, TemporaryPassword = (withheld)");
        return true;
    }
}

public sealed class CreateUserAccountCommandValidator : AbstractValidator<CreateUserAccountCommand>
{
    public CreateUserAccountCommandValidator() =>
        this.AddAccountRules(x => x.FirstName, x => x.LastName, x => x.Email, x => x.PrimaryAgencyId, x => x.Roles, x => x.AgencyIds);
}

public sealed class CreateUserAccountHandler(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment,
    LastAdministratorRule administrators,
    ITenantProvider tenantProvider) : IRequestHandler<CreateUserAccountCommand, CreatedUserAccount>
{
    /// <summary>The answer when the roles could not be given and the account made for them could not be removed.</summary>
    public const string AccountLeftWithoutRoles =
        "The account was made but its roles could not be given, and it could not be removed again. Find it in the list, "
        + "and give it its roles or delete it.";

    public async Task<CreatedUserAccount> Handle(CreateUserAccountCommand request, CancellationToken cancellationToken)
    {
        // One at a time with the other role and user saves (roadmap 1.3 PR 7c): the separation check of the roles given sees
        // every role change made before it.
        var roles = UserAccountInputRules.Roles(request.Roles);
        var agencyIds = UserAccountInputRules.Agencies(request.AgencyIds);
        await using var serialized = await administrators.EnterForUserAsync(
            Guid.Empty, agencyIds.Append(request.PrimaryAgencyId), cancellationToken);

        // The roles are checked before the account is made, as given to a user with no role yet in the agencies it will belong
        // to where the administrator holds admin.users (an agency outside them is refused by the create itself).
        var (_, reach) = await assignment.CallerAsync(cancellationToken);
        var agenciesAfter = agencyIds.Append(request.PrimaryAgencyId).Where(reach.Contains).Distinct().ToList();
        _ = await assignment.CheckAsync(
            new UserRoleAccount(Guid.Empty, tenantProvider.GetJurisdictionId(), request.PrimaryAgencyId, IsActive: true, [], agenciesAfter),
            roles, agenciesAfter, cancellationToken);

        var created = await users.CreateAsync(new NewUserAccount(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            request.Email.Trim(),
            tenantProvider.GetJurisdictionId(),
            request.PrimaryAgencyId,
            agencyIds));

        // A body naming an agency that is not the administrator's to grant is refused (403), not "not found": no user is named.
        UserAccountRefusals.ThrowIfAny(created.Refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);
        if (created is not { UserId: { } id, TemporaryPassword: { } password })
            throw new InvalidOperationException("The account could not be created. Try again.");

        try
        {
            var account = await store.FindAsync(id, cancellationToken) ?? throw UserAccountRefusals.NotFound();
            await assignment.ApplyAsync(await assignment.CheckAsync(account, roles, account.Agencies, cancellationToken), cancellationToken);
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
                throw new InvalidOperationException(AccountLeftWithoutRoles, refused);
            throw;
        }

        return new CreatedUserAccount(id, password);
    }
}
