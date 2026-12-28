using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users.Commands.UnlockUserAccount;

/// <summary>
/// Ends a user's lockout and clears the failed-attempt count (classic B1a, <c>POST /api/v1/users/{id}/unlock</c>; CJIS AC-7
/// administrator release), for a user the administrator manages, as the Users page's Unlock does.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record UnlockUserAccountCommand(Guid UserId) : IRequest<Unit>;

public sealed class UnlockUserAccountCommandValidator : AbstractValidator<UnlockUserAccountCommand>
{
    public UnlockUserAccountCommandValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class UnlockUserAccountHandler(IUserAccountAdministration users) : IRequestHandler<UnlockUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(UnlockUserAccountCommand request, CancellationToken cancellationToken)
    {
        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        UserAccountRefusals.ThrowIfAny(await users.UnlockAsync(request.UserId), UserAccountRefusals.OutsideAgency.IsTheUsers);
        return Unit.Value;
    }
}
