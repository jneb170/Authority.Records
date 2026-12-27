using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Users.Commands.UnlockLockedOutAdministrator;

/// <summary>
/// A Super user ends the lockout of an administrator nobody else can unlock (roadmap 1.5; <see cref="LockedOutAdministratorRule"/>; CJIS
/// AC-7 administrator release), in place of the runbook's SQL. It ends the lockout and clears the count of wrong tries, as
/// <c>UnlockUserAccountCommand</c> does for an agency's administrator, and leaves the password and the second factor as they are.
/// Somebody who is no administrator, a Super user among them, is not found; one another administrator can unlock is refused.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record UnlockLockedOutAdministratorCommand(Guid UserId) : IRequest;

public sealed class UnlockLockedOutAdministratorValidator : AbstractValidator<UnlockLockedOutAdministratorCommand>
{
    public UnlockLockedOutAdministratorValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class UnlockLockedOutAdministratorHandler(
    IUserRoleStore store, LockedOutAdministratorRule rule, IAccountLockouts lockouts, IUserAccountAdministration users)
    : IRequestHandler<UnlockLockedOutAdministratorCommand>
{
    public const string AnotherAdministratorCanCode = "super-unlock.another-administrator";
    public const string AnotherAdministratorCan =
        "Another administrator can sign in and unlock this person on the Users page, so a Super user can't. Nothing was changed.";

    public const string NotLockedCode = "super-unlock.not-locked";
    public const string NotLocked = "This person is not locked out, or their account was deactivated. Nothing was changed.";

    public async Task Handle(UnlockLockedOutAdministratorCommand request, CancellationToken cancellationToken)
    {
        var account = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        var answer = await rule.CheckAsync(account, cancellationToken);
        if (answer == SuperUnlock.NotAnAdministrator)
            throw UserAccountRefusals.NotFound();
        // Before who else could: nobody is sent to a colleague for an account that is not locked any more.
        if (!await lockouts.IsLockedOutAsync(request.UserId, cancellationToken))
            throw new DomainException(NotLockedCode, NotLocked);
        if (answer == SuperUnlock.AnotherAdministratorCan)
            throw new DomainException(AnotherAdministratorCanCode, AnotherAdministratorCan);

        var refused = await users.UnlockAsync(request.UserId);
        // Refused because somebody else's unlock was saved at that moment.
        if (refused.Count > 0 && !await lockouts.IsLockedOutAsync(request.UserId, cancellationToken))
            throw new DomainException(NotLockedCode, NotLocked);
        UserAccountRefusals.ThrowIfAny(refused, UserAccountRefusals.OutsideAgency.IsTheUsers);
    }
}
