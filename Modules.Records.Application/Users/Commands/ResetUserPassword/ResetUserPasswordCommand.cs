using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Commands.ResetUserPassword;

/// <summary>
/// Replaces a user's password with a temporary one the application generates (classic B1a,
/// <c>POST /api/v1/users/{id}/password-reset</c>; roadmap 1.5, D14), answered once: the new security stamp signs the user out
/// everywhere, and they set their own at the next sign-in, within 7 days. Held to the user service's rules: a user the
/// administrator manages, no demo account while the demo runs, and the account-takeover rule (D37) with its Warn-mode row
/// first. An administrator's own password is not reset here (the owner's ruling of 13 December): that would skip the check
/// of their current password, so they change it on their password page (<see cref="OwnPasswordResetRefusedException"/>).
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record ResetUserPasswordCommand(Guid UserId) : IRequest<TemporaryPasswordIssued>;

/// <summary>The temporary password, shown once (D14). Its <see cref="object.ToString"/> leaves it out.</summary>
public sealed record TemporaryPasswordIssued(string TemporaryPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("TemporaryPassword = (withheld)");
        return true;
    }
}

public sealed class ResetUserPasswordCommandValidator : AbstractValidator<ResetUserPasswordCommand>
{
    public ResetUserPasswordCommandValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class ResetUserPasswordHandler(IUserAccountAdministration users, ITenantProvider tenantProvider)
    : IRequestHandler<ResetUserPasswordCommand, TemporaryPasswordIssued>
{
    public async Task<TemporaryPasswordIssued> Handle(ResetUserPasswordCommand request, CancellationToken cancellationToken)
    {
        if (request.UserId == tenantProvider.GetUserId())
            throw new OwnPasswordResetRefusedException();
        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();

        var reset = await users.ResetPasswordAsync(request.UserId);
        UserAccountRefusals.ThrowIfAny(reset.Refusals, UserAccountRefusals.OutsideAgency.IsTheUsers);
        return reset.TemporaryPassword is { } password
            ? new TemporaryPasswordIssued(password)
            : throw new InvalidOperationException("The password could not be reset. Try again.");
    }
}
