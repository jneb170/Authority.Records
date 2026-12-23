using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Users.Commands.DeleteUserAccount;

/// <summary>
/// Deletes a user's account and its agency memberships (classic B1a, <c>DELETE /api/v1/users/{id}</c>), as the Users page's
/// delete does, for a user the administrator manages. A demo account is not deleted while the demo runs (the owner's
/// ruling of 12 December). Refused too (roadmap 1.3 PR 7b, the owner's ruling of 13 December, #702): one's own account (Q6),
/// a user whose roles grant more than the administrator holds in their agencies (Q2, restricted access aside, D27), and
/// the last administrator of one of the user's agencies (<see cref="LastAdministratorRule"/>). The narrative templates the person
/// kept for themselves go with the account (roadmap 3.11, D32): nobody else can read or delete them.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record DeleteUserAccountCommand(Guid UserId) : IRequest<Unit>;

public sealed class DeleteUserAccountCommandValidator : AbstractValidator<DeleteUserAccountCommand>
{
    public DeleteUserAccountCommandValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class DeleteUserAccountHandler(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment,
    IAgencyRolePermissions roles,
    IAgencyDirectory agencies,
    IPeoplesOwnTemplates templates) : IRequestHandler<DeleteUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(DeleteUserAccountCommand request, CancellationToken cancellationToken)
    {
        using var serialized = await LastAdministratorRule.SerializeAsync(cancellationToken);

        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        if (await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(UserAccountRefusals.DemoAccountNotDeleted);

        assignment.ThrowIfOwnAccount(request.UserId, UserAccountRefusals.OwnDeletion);
        var account = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        await assignment.ThrowIfHoldsMoreAsync(account, UserRoleAssignmentRule.HoldsMore, cancellationToken);
        await LastAdministratorRule.ThrowIfLeftWithoutAsync(store, roles, agencies, account, after: null, cancellationToken);

        // Before the account, which is in another database: were it the other way round, a failure between the two would leave
        // templates that name nobody, and no one could reach them. This way the administrator deletes the account again.
        await templates.DeleteAllAsync(request.UserId, cancellationToken);
        UserAccountRefusals.ThrowIfAny(await users.DeleteAsync(request.UserId), UserAccountRefusals.OutsideAgency.IsTheUsers);
        return Unit.Value;
    }
}
