using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Commands.ResetUserAuthenticator;

/// <summary>
/// Turns off a user's authenticator app and voids its key and recovery codes, for a lost or replaced phone (classic B1a,
/// <c>POST /api/v1/users/{id}/mfa-reset</c>), as the Users page's Reset does: the user's sessions end, and at their next
/// sign-in they choose a new password (roadmap 1.5, D14) and enrol a new app. Held to the account-takeover rule (D37), with
/// its Warn-mode row first, for a user the administrator manages. A demo account's is not reset while the demo runs. An
/// administrator's own is not reset here (the owner's ruling of 13 December, #702): that would skip the check of their second
/// factor, so they reset it on their two-step sign-in page (<see cref="OwnAuthenticatorResetRefusedException"/>).
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record ResetUserAuthenticatorCommand(Guid UserId) : IRequest<Unit>;

public sealed class ResetUserAuthenticatorCommandValidator : AbstractValidator<ResetUserAuthenticatorCommand>
{
    public ResetUserAuthenticatorCommandValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class ResetUserAuthenticatorHandler(IUserAccountAdministration users, ITenantProvider tenantProvider)
    : IRequestHandler<ResetUserAuthenticatorCommand, Unit>
{
    public async Task<Unit> Handle(ResetUserAuthenticatorCommand request, CancellationToken cancellationToken)
    {
        if (request.UserId == tenantProvider.GetUserId())
            throw new OwnAuthenticatorResetRefusedException();
        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        // The reset marks the account to choose a new password at its next sign-in, which a demo account's own change is
        // refused (D16): every visitor would be stuck, as a password reset would leave them (the owner's ruling of 12 December).
        if (await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(UserAccountRefusals.DemoAccountAuthenticatorNotReset);
        UserAccountRefusals.ThrowIfAny(await users.ResetAuthenticatorAsync(request.UserId), UserAccountRefusals.OutsideAgency.IsTheUsers);
        return Unit.Value;
    }
}
