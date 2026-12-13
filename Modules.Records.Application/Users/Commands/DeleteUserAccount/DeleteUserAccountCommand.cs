using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users.Commands.DeleteUserAccount;

/// <summary>
/// Deletes a user's account and its agency memberships (classic B1a, <c>DELETE /api/v1/users/{id}</c>), as the Users page's
/// delete does, for a user the administrator manages. A demo account is not deleted while the demo runs (the owner's
/// ruling of 12 December).
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record DeleteUserAccountCommand(Guid UserId) : IRequest<Unit>;

public sealed class DeleteUserAccountCommandValidator : AbstractValidator<DeleteUserAccountCommand>
{
    public DeleteUserAccountCommandValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class DeleteUserAccountHandler(IUserAccountAdministration users) : IRequestHandler<DeleteUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(DeleteUserAccountCommand request, CancellationToken cancellationToken)
    {
        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        if (await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new UnauthorizedAccessException(UserAccountRefusals.DemoAccountNotDeleted);

        UserAccountRefusals.ThrowIfAny(await users.DeleteAsync(request.UserId), UserAccountRefusals.OutsideAgency.IsTheUsers);
        return Unit.Value;
    }
}
